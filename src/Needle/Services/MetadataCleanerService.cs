using System;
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

            if (string.IsNullOrWhiteSpace(title) || IsJunk(title, words))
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
            if (string.IsNullOrWhiteSpace(artist))
                artist = "Unknown Artist";

            return (title, artist);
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

        private static bool IsJunk(string value, IReadOnlyCollection<string> words)
        {
            var compact = Regex.Replace(value, @"[\W_]", "");
            if (compact.Length == 0)
                return true;
            // All-digit titles such as "1999" or "4:44" are real songs, not watermark junk.
            var bare = Clean(value, words);
            return string.IsNullOrWhiteSpace(bare) || IsUnknown(bare);
        }

        private static string Clean(string? raw, IReadOnlyCollection<string> words)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var value = raw.Replace('_', ' ');

            // Bracketed notes that mention a site, a URL or a quality tag: "[Site.com]", "(320kbps)", "{Official Video}"
            value = BracketGroup.Replace(value, m => GroupIsJunk(m.Groups[1].Value, words) ? " " : m.Value);
            value = Url.Replace(value, " ");
            value = Regex.Replace(value, @"\b\d{2,4}\s*kbps\b", " ", RegexOptions.IgnoreCase);

            // Whole words from the blocklist, but only while something readable would remain
            foreach (var word in words.OrderByDescending(w => w.Length))
            {
                var pattern = @"(?<![\w@.])" + Regex.Escape(word) + @"(?![\w])";
                var candidate = Regex.Replace(value, pattern, " ", RegexOptions.IgnoreCase);
                if (!string.IsNullOrWhiteSpace(StripSeparators(candidate)))
                    value = candidate;
            }

            value = StripSeparators(value);
            value = Regex.Replace(value, @"\s{2,}", " ");
            return value.Trim();
        }

        private static bool GroupIsJunk(string inner, IReadOnlyCollection<string> words)
        {
            if (Url.IsMatch(inner) || inner.Contains("www.", StringComparison.OrdinalIgnoreCase))
                return true;
            if (Regex.IsMatch(inner, @"\d{2,4}\s*kbps", RegexOptions.IgnoreCase))
                return true;
            var compact = Regex.Replace(inner, @"[\W_]", "");
            if (compact.Length > 0 && compact.All(char.IsDigit))
                return true;
            return words.Any(w => Regex.IsMatch(inner, @"(?<![\w@.])" + Regex.Escape(w) + @"(?![\w])", RegexOptions.IgnoreCase));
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
