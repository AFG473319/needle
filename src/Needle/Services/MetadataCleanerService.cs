using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Needle.Services
{
    /// <summary>
    /// Turns watermarked tags into readable ones: site names, URLs and quality notes are removed and,
    /// when a title is empty or unreadable, the file name is used instead. The audio files are never touched.
    /// </summary>
    public sealed class MetadataCleanerService
    {
        // Always applied; the user's own list from Settings is added on top.
        public const string DefaultBlocklist =
            "320kbps|320 kbps|128kbps|256kbps|mp3|mp4|hd|4k|flac|wav|official video|official audio|official|lyric video|lyrics|lyric|" +
            "full song|free download|download|high quality|hq|audio|video|remastered|remaster|full album|original";

        private static readonly Regex BracketGroup = new(@"[\[\(（{【「<]([^\]\)）}】」>]*)[\]\)）}】」>]", RegexOptions.Compiled);
        private static readonly Regex Url = new(@"\b(?:www\.)?[\w\-]+(?:\.[\w\-]+)*\.(?:com|net|org|ir|me|cc|io|xyz|fm|info|site|club|store|online|tk|pw)\b[^\s]*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SeparatorSplit = new(@"\s+[-–—|•·~]\s+|\s*[-–—|•·]\s*", RegexOptions.Compiled);
        private static readonly Regex BracketOrParen = new(@"[\(\[\{]([^\(\)\[\]\{\}]*)[\)\]\}]", RegexOptions.Compiled);
        private static readonly Regex TitleSeparator = new(@"\s+[-–—|]\s+", RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex MultiWhitespace = new(@"\s{2,}", RegexOptions.Compiled);
        private static readonly Regex TokenSplit = new(@"[\s\-_/&,.]+", RegexOptions.Compiled);
        private static readonly Regex ShortsTag = new(@"\s*#shorts?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex KbpsWord = new(@"\b\d{2,4}\s*kbps\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex KbpsAnywhere = new(@"\d{2,4}\s*kbps", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex NonWordOrUnderscore = new(@"[\W_]", RegexOptions.Compiled);
        private static readonly Regex TopicSuffix = new(@"\s*[-–—]\s*Topic\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VevoSuffix = new(@"VEVO\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex OfficialSuffix = new(@"\s+Official\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly char[] BracketOpenChars = { '[', '(', '（', '{', '【', '「', '<' };
        private static readonly char[] VideoNoiseBracketChars = { '[', '(', '{' };
        private static readonly char[] TitleSeparatorChars = { '-', '–', '—', '|' };

        // A blocklist word turns into one cached pattern reused for every tag; building
        // Regex.Replace with a pattern string per word overflows the runtime cache. These
        // run a handful of times per library, so interpreted matching avoids the one-time
        // compilation cost of RegexOptions.Compiled.
        private static readonly ConcurrentDictionary<string, Regex> WordPatterns = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Regex> ArtistPrefixPatterns = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string[]> SortedWords = new();

        /// <summary>Blocklist words longest first, computed once per list instance instead of on every tag.</summary>
        private static string[] LongestFirst(IReadOnlyCollection<string> words)
        {
            if (words is string[] array && IsLongestFirst(array))
                return array;
            return SortedWords.GetValue(words, w => Enumerable.OrderByDescending((IReadOnlyCollection<string>)w, x => x.Length).ToArray());
        }

        private static bool IsLongestFirst(string[] words)
        {
            for (var i = 1; i < words.Length; i++)
                if (words[i].Length > words[i - 1].Length)
                    return false;
            return true;
        }

        private static Regex WordPattern(string word)
            => WordPatterns.GetOrAdd(word, w => new Regex(@"(?<![\w@.])" + Regex.Escape(w) + @"(?![\w])", RegexOptions.IgnoreCase));

        private static readonly HashSet<string> DecorationWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "official", "officiel", "video", "music", "lyric", "lyrics", "audio", "visualizer", "visualiser",
            "hd", "hq", "4k", "mv", "m", "v", "1080p", "720p", "full", "track", "song", "clip"
        };

        public static string[] ParseBlocklist(string? userList)
        {
            var words = new List<string>(DefaultBlocklist.Split('|'));
            if (!string.IsNullOrWhiteSpace(userList))
            {
                foreach (var part in Regex.Split(userList, "[|\n,;]"))
                {
                    var w = part.Trim();
                    if (w.Length > 0)
                        words.Add(w);
                }
            }
            return words.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>Cleans a title, falling back to "Artist - Title" from the file name when the tag is unusable.</summary>
        public (string Title, string Artist) CleanTitle(string rawTitle, string rawArtist, string filePath, IReadOnlyCollection<string> words)
        {
            var title = Clean(rawTitle, words);
            var artist = Clean(rawArtist, words);
            var fileName = Path2.GetFileNameWithoutExtension(filePath);

            if (string.IsNullOrWhiteSpace(title) || IsJunk(title))
            {
                var fromFile = Clean(fileName, words);
                var parts = SeparatorSplit.Split(fromFile).Where(p => p.Trim().Length > 0).ToList();
                if (parts.Count >= 2 && (IsUnknown(artist) || string.IsNullOrWhiteSpace(artist)))
                {
                    artist = parts[0].Trim();
                    title = string.Join(" - ", parts.Skip(1)).Trim();
                }
                else
                {
                    title = fromFile;
                }
            }

            if (string.IsNullOrWhiteSpace(title))
                title = fileName;
            var pair = CleanArtistAndTitle(title, artist);
            title = pair.Title;
            artist = pair.Artist;
            if (string.IsNullOrWhiteSpace(artist))
                artist = "Unknown Artist";

            return (title, artist);
        }

        /// <summary>True for placeholder artist names that carry no real singer.</summary>
        public static bool IsUnknownArtist(string? artist)
            => string.IsNullOrWhiteSpace(artist)
               || artist.Trim().Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
               || artist.Trim().Equals("Unknown", StringComparison.OrdinalIgnoreCase);

        /// <summary>Strips channel suffixes like " - Topic" or "VEVO" so artist names read cleanly.</summary>
        public static string CleanChannelName(string? channel)
        {
            var original = (channel ?? string.Empty).Trim();
            if (original.Length == 0)
                return string.Empty;

            var name = original;
            if (name.IndexOf("topic", StringComparison.OrdinalIgnoreCase) >= 0)
                name = TopicSuffix.Replace(name, string.Empty);
            if (name.IndexOf("vevo", StringComparison.OrdinalIgnoreCase) >= 0)
                name = VevoSuffix.Replace(name, string.Empty);
            if (name.IndexOf("official", StringComparison.OrdinalIgnoreCase) >= 0)
                name = OfficialSuffix.Replace(name, string.Empty);
            name = Whitespace.Replace(name, " ").Trim().Trim('-', '–', '—', '|', ',', ';').Trim();
            return name.Length > 0 ? name : original;
        }

        /// <summary>True when bracket text is a YouTube-style 11-character video id rather than a real note.</summary>
        public static bool LooksLikeVideoId(string? inner)
        {
            var value = (inner ?? string.Empty).Trim();
            if (value.Length != 11 || !value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
                return false;
            return value.Any(char.IsDigit)
                   || value.Any(c => c is '_' or '-')
                   || (value.Any(char.IsUpper) && value.Any(char.IsLower));
        }

        /// <summary>Removes video ids, "(Official Video)" / "[Lyrics]" notes and "#shorts", keeping
        /// meaningful brackets such as "(Live)" or "(Acoustic)" and never returning an empty string
        /// when the input held real words.</summary>
        public static string StripVideoAndNoise(string? raw)
        {
            var original = (raw ?? string.Empty).Trim();
            if (original.Length == 0)
                return string.Empty;

            var text = original;
            if (text.IndexOfAny(VideoNoiseBracketChars) >= 0)
                text = BracketOrParen.Replace(text, m => LooksLikeVideoId(m.Groups[1].Value) || IsDecorationPhrase(m.Groups[1].Value)
                    ? " "
                    : m.Value);
            if (text.IndexOf("#short", StringComparison.OrdinalIgnoreCase) >= 0)
                text = ShortsTag.Replace(text, " ");

            if (text.IndexOfAny(TitleSeparatorChars) < 0)
            {
                var single = Whitespace.Replace(text, " ").Trim().Trim('-', '–', '—', '|', ',', ';').Trim();
                return single.Length > 0 ? single : original;
            }

            var segments = TitleSeparator.Split(text)
                .Select(segment => Whitespace.Replace(segment, " ").Trim())
                .Where(segment => segment.Length > 0)
                .ToList();
            var meaningful = segments.Where(segment => !IsDecorationPhrase(segment)).ToList();
            if (meaningful.Count > 0)
                segments = meaningful;

            var result = string.Join(" - ", segments);
            result = Whitespace.Replace(result, " ").Trim().Trim('-', '–', '—', '|', ',', ';').Trim();
            return result.Length > 0 ? result : original;
        }

        /// <summary>Removes a leading "Artist - " or "Artist " prefix from a song title when the
        /// singer is already known, so queries and tags do not repeat the singer.</summary>
        public static string StripArtistPrefix(string? title, string? artist)
        {
            var value = (title ?? string.Empty).Trim();
            var name = (artist ?? string.Empty).Trim();
            if (value.Length == 0 || IsUnknownArtist(name))
                return value;

            var pattern = ArtistPrefixPatterns.GetOrAdd(name,
                n => new Regex(@"^" + Regex.Escape(n) + @"(?:\s*[-–—:|]\s*|\s+)(.+)$", RegexOptions.IgnoreCase));
            var match = pattern.Match(value);
            if (match.Success)
            {
                var rest = match.Groups[1].Value.Trim();
                if (rest.Length > 0)
                    return rest;
            }
            return value;
        }

        /// <summary>Turns a messy raw title and channel/tag artist into a clean (artist, song title)
        /// pair: splits "Artist - Song" when the artist is unknown, or removes a repeated artist prefix.</summary>
        public static (string Artist, string Title) CleanArtistAndTitle(string? rawTitle, string? rawArtist)
        {
            var artist = CleanChannelName(rawArtist);
            var title = StripVideoAndNoise(rawTitle);
            if (title.Length == 0)
                title = (rawTitle ?? string.Empty).Trim();

            if (IsUnknownArtist(artist))
            {
                var match = TitleSeparator.Match(title);
                if (match.Success)
                {
                    var left = title[..match.Index].Trim();
                    var right = title[(match.Index + match.Length)..].Trim();
                    var words = left.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    if (right.Length > 0 && left.Length > 0 && left.Length <= 50 && words is >= 1 and <= 6
                        && left.Any(char.IsLetter) && !IsDecorationPhrase(left))
                    {
                        return (left, right);
                    }
                }
                return (artist.Length > 0 ? artist : "Unknown Artist", title);
            }

            return (artist, StripArtistPrefix(title, artist));
        }

        internal static bool IsDecorationPhrase(string? phrase)
        {
            var tokens = TokenSplit.Split((phrase ?? string.Empty).Trim())
                .Select(token => token.Trim())
                .Where(token => token.Length > 0)
                .ToList();
            return tokens.Count > 0 && tokens.All(token => DecorationWords.Contains(token));
        }

        public string CleanName(string raw, IReadOnlyCollection<string> words)
        {
            var value = Clean(raw, words);
            if (string.IsNullOrWhiteSpace(value))
                value = "Unknown Artist";
            return value;
        }

        /// <summary>Album is optional: a blank or placeholder tag stays blank.</summary>
        public string CleanAlbum(string raw, IReadOnlyCollection<string> words)
        {
            var value = Clean(raw, words);
            return value.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase) ? string.Empty : value;
        }

        public bool IsChanged(string raw, string cleaned) => !string.Equals(raw?.Trim(), cleaned, StringComparison.Ordinal);

        private static bool IsUnknown(string artist)
            => artist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase) || artist.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

        private static bool IsJunk(string value)
        {
            var compact = NonWordOrUnderscore.Replace(value, "");
            if (compact.Length == 0)
                return true;
            // The value is already cleaned; only placeholder names still count as junk.
            // All-digit titles such as "1999" or "4:44" are real songs, not watermark junk.
            return string.IsNullOrWhiteSpace(value) || IsUnknown(value);
        }

        private static string Clean(string? raw, IReadOnlyCollection<string> words)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            // Remove video-id brackets before '_' becomes a space, otherwise ids like
            // "MkElfR_NPBI" turn into "MkElfR NPBI" and hide from the id detector.
            var value = raw.IndexOfAny(BracketOpenChars) >= 0
                ? BracketGroup.Replace(raw, m => LooksLikeVideoId(m.Groups[1].Value) ? " " : m.Value)
                : raw;
            value = value.Replace('_', ' ');

            // Bracketed notes that mention a site, a URL or a quality tag: "[Site.com]", "(320kbps)", "{Official Video}"
            if (value.IndexOfAny(BracketOpenChars) >= 0)
                value = BracketGroup.Replace(value, m => GroupIsJunk(m.Groups[1].Value, words) ? " " : m.Value);
            if (value.IndexOf('.') >= 0)
                value = Url.Replace(value, " ");
            if (value.IndexOf("kbps", StringComparison.OrdinalIgnoreCase) >= 0)
                value = KbpsWord.Replace(value, " ");

            // Whole words from the blocklist, but only while something readable would remain
            foreach (var word in LongestFirst(words))
            {
                if (value.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var candidate = WordPattern(word).Replace(value, " ");
                if (!string.IsNullOrWhiteSpace(StripSeparators(candidate)))
                    value = candidate;
            }

            value = StripSeparators(value);
            value = MultiWhitespace.Replace(value, " ");
            return value.Trim();
        }

        private static bool GroupIsJunk(string inner, IReadOnlyCollection<string> words)
        {
            if ((inner.IndexOf('.') >= 0 && Url.IsMatch(inner)) || inner.Contains("www.", StringComparison.OrdinalIgnoreCase))
                return true;
            if (LooksLikeVideoId(inner))
                return true;
            if (inner.IndexOf("kbps", StringComparison.OrdinalIgnoreCase) >= 0 && KbpsAnywhere.IsMatch(inner))
                return true;
            var compact = NonWordOrUnderscore.Replace(inner, "");
            if (compact.Length > 0 && compact.All(char.IsDigit))
                return true;
            return words.Any(w => inner.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 && WordPattern(w).IsMatch(inner));
        }

        private static string StripSeparators(string value)
            => value.Trim(' ', '-', '–', '—', '|', '•', '·', '~', '_', '.', ':');
    }

    internal static class Path2
    {
        public static string GetFileNameWithoutExtension(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            var name = System.IO.Path.GetFileName(path);
            if (string.IsNullOrEmpty(name))
                return string.Empty;
            var dot = name.LastIndexOf('.');
            return dot > 0 ? name[..dot] : name;
        }
    }
}
