using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;
using Needle.ViewModels;
using ImageSource = System.Windows.Media.ImageSource;

namespace Needle.Services
{
    /// <summary>One search result offered on the download page, as reported by yt-dlp.</summary>
    public sealed class DownloadResultItem : ObservableObject
    {
        private ImageSource? _thumbnail;

        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public double DurationSeconds { get; set; }
        public string ThumbnailUrl { get; set; } = string.Empty;

        /// <summary>Decoded thumbnail for the result row, filled in after the explicit search.</summary>
        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (SetProperty(ref _thumbnail, value))
                    OnPropertyChanged(nameof(HasThumbnail));
            }
        }

        public bool HasThumbnail => Thumbnail != null;

        public string DurationText => FormatDuration(DurationSeconds);
        public string Subtitle => string.IsNullOrWhiteSpace(Artist)
            ? DurationText
            : $"{Artist} • {DurationText}";

        internal static string FormatDuration(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds <= 0)
                return "0:00";
            var ts = TimeSpan.FromSeconds(seconds);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : ts.ToString(@"m\:ss");
        }
    }

    /// <summary>
    /// Optional, user-triggered song downloading through yt-dlp. Nothing here runs on its
    /// own: a search or download starts only from the download page's buttons, the audio is
    /// saved as a plain file in a folder the user picked, and cookies are passed (--cookies)
    /// only when the user explicitly supplies and enables their own cookie file. yt-dlp ships
    /// next to the app (bundled at build time); if a copy is
    /// missing it is also looked for in the per-user tools folder and on the PATH. Needle
    /// never downloads or installs it.
    /// </summary>
    public sealed class DownloadService
    {
        public const int SearchResultLimit = 10;

        /// <summary>Prefer a single ready-made audio file (M4A, then MP3, then anything) so
        /// no ffmpeg re-encode is needed on a stock Windows install.</summary>
        internal const string BestAudioFormat = "bestaudio[ext=m4a]/bestaudio[ext=mp3]/bestaudio";

        /// <summary>Bandwidth cap for downloads, so a song never saturates the connection.</summary>
        internal const string RateLimit = "20M";

        private const string YouTubeSearchPrefix = "ytsearch";
        private const string SoundCloudSearchPrefix = "scsearch";
        private const string DestinationMarker = "Destination:";

        /// <summary>Clips and shorts shorter than this are dropped from search results; a song is never this brief.</summary>
        private const double MinimumSongSeconds = 20;


        private readonly Func<string?> _pathResolver;

        public DownloadService(Func<string?>? pathResolver = null)
        {
            _pathResolver = pathResolver ?? FindYtDlp;
        }

        public string? ResolvePath() => _pathResolver();

        public bool IsAvailable => ResolvePath() != null;

        /// <summary>Where a yt-dlp executable may live, best first. Pure: testable without launching anything.</summary>
        public static IEnumerable<string> CandidatePaths(string baseDirectory, string localAppDataDirectory, string? pathVariable)
        {
            if (!string.IsNullOrWhiteSpace(baseDirectory))
                yield return Path.Combine(baseDirectory, "yt-dlp.exe");
            if (!string.IsNullOrWhiteSpace(localAppDataDirectory))
                yield return Path.Combine(localAppDataDirectory, "Needle", "tools", "yt-dlp.exe");
            if (!string.IsNullOrWhiteSpace(pathVariable))
            {
                foreach (var entry in pathVariable.Split(';'))
                {
                    var dir = entry.Trim().Trim('"');
                    if (dir.Length > 0)
                        yield return Path.Combine(dir, "yt-dlp.exe");
                }
            }
        }

        public static string? FindYtDlp()
        {
            var baseDirectory = AppContext.BaseDirectory;
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var pathVariable = Environment.GetEnvironmentVariable("PATH");
            foreach (var candidate in CandidatePaths(baseDirectory, localAppData, pathVariable))
            {
                try
                {
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Turns free text into a yt-dlp search argument for the chosen source.
        /// Control characters are stripped; the query is still passed as one process argument either way.</summary>
        public static string BuildSearchArgument(string? query, DownloadSource source = DownloadSource.YouTube)
        {
            var cleaned = CleanQuery(query);
            if (cleaned.Length == 0)
                return string.Empty;
            var prefix = source == DownloadSource.SoundCloud ? SoundCloudSearchPrefix : YouTubeSearchPrefix;
            return $"{prefix}{SearchResultLimit}:{cleaned}";
        }

        internal static string CleanQuery(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return string.Empty;
            var chars = new List<char>();
            var pendingSpace = false;
            foreach (var c in query)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = chars.Count > 0;
                    continue;
                }
                if (char.IsControl(c))
                    continue;
                if (pendingSpace)
                {
                    chars.Add(' ');
                    pendingSpace = false;
                }
                chars.Add(c);
            }
            return new string(chars.ToArray()).Trim();
        }

        public static bool IsHttpUrl(string? text, out string url)
        {
            url = string.Empty;
            var trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace))
                return false;
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrEmpty(uri.Host))
            {
                url = trimmed;
                return true;
            }
            return false;
        }

        public static bool IsPathInside(string? path, string? folder)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder))
                return false;
            try
            {
                var fullPath = Path.GetFullPath(path);
                var fullFolder = Path.GetFullPath(folder);
                if (!fullFolder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    fullFolder += Path.DirectorySeparatorChar;
                return fullPath.StartsWith(fullFolder, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(Path.GetFullPath(path), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Strips decoration such as "(Official Video)", "[Lyrics]", a trailing video id
        /// or "| Official Track" so the list and saved names show the song name. Brackets with
        /// real words ("(Live)", "(Acoustic)") are kept.</summary>
        public static string CleanResultTitle(string? title)
            => MetadataCleanerService.StripVideoAndNoise(title);

        /// <summary>Channel names for auto-generated artist channels carry suffixes like
        /// " - Topic" or "VEVO"; strip them so the artist reads as the name itself.</summary>
        public static string CleanChannelName(string? channel)
            => MetadataCleanerService.CleanChannelName(channel);

        /// <summary>Splits "Artist - Song" into artist and song, keeping the cleaned channel
        /// name as the artist when the title carries no such prefix.</summary>
        public static (string Artist, string Title) SplitArtistAndTitle(string? cleanedTitle, string? channel)
        {
            var title = (cleanedTitle ?? string.Empty).Trim();
            var channelArtist = CleanChannelName(channel);
            var match = Regex.Match(title, @"\s+[-–—|]\s+");
            if (match.Success)
            {
                var left = title[..match.Index].Trim();
                var right = title[(match.Index + match.Length)..].Trim();
                var words = left.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (right.Length > 0
                    && left.Length > 0 && left.Length <= 40
                    && words > 0 && words <= 5
                    && left.Any(char.IsLetter)
                    && !MetadataCleanerService.IsDecorationPhrase(left))
                {
                    return (left, right);
                }
            }
            return (channelArtist, title);
        }

        /// <summary>Parses yt-dlp's flat-playlist JSON into result rows. Unknown shapes yield
        /// an empty list rather than throwing, so a format change degrades to "no results".</summary>
        public static List<DownloadResultItem> ParseSearchResults(string? json)
        {
            var results = new List<DownloadResultItem>();
            if (string.IsNullOrWhiteSpace(json))
                return results;

            try
            {
                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("entries", out var entries)
                    || entries.ValueKind != JsonValueKind.Array)
                    return results;

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries.EnumerateArray())
                {
                    var rawTitle = GetString(entry, "title");
                    var id = GetString(entry, "id");
                    var url = GetString(entry, "webpage_url");
                    if (!IsHttpUrl(url, out var _) && IsHttpUrl(GetString(entry, "url"), out var directUrl))
                        url = directUrl;
                    if (!IsHttpUrl(url, out var _))
                    {
                        // Only fabricate a watch link for a real YouTube id; other sources
                        // (such as SoundCloud) carry their own webpage_url.
                        url = YouTubeVideoId.IsMatch(id) ? "https://www.youtube.com/watch?v=" + id : string.Empty;
                    }
                    if (url.Length == 0 || rawTitle.Length == 0)
                        continue;

                    // Live streams and clips/shorts are never the song the user is after.
                    var liveStatus = GetString(entry, "live_status");
                    if (liveStatus.StartsWith("is_live", StringComparison.OrdinalIgnoreCase)
                        || liveStatus.StartsWith("is_upcoming", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var duration = GetDouble(entry, "duration");
                    if (duration > 0 && duration < MinimumSongSeconds)
                        continue;
                    if (!seen.Add(url))
                        continue;

                    var channel = GetString(entry, "channel");
                    if (channel.Length == 0)
                        channel = GetString(entry, "uploader");
                    if (channel.Length == 0)
                        channel = GetString(entry, "artist");
                    if (channel.Length == 0)
                        channel = GetString(entry, "creator");

                    var cleanedTitle = CleanResultTitle(rawTitle);
                    if (cleanedTitle.Length == 0)
                        cleanedTitle = rawTitle;
                    var (artist, songTitle) = SplitArtistAndTitle(cleanedTitle, channel);
                    if (songTitle.Length == 0)
                        continue;

                    results.Add(new DownloadResultItem
                    {
                        Title = songTitle,
                        Artist = artist,
                        Url = url,
                        Id = id,
                        DurationSeconds = duration,
                        ThumbnailUrl = ExtractThumbnailUrl(entry, id)
                    });
                }
            }
            catch (JsonException)
            {
                return new List<DownloadResultItem>();
            }
            return results;
        }

        /// <summary>Extracts the percentage from a yt-dlp progress line, or null for other lines.</summary>
        public static double? ParseProgressPercent(string? line)
        {
            if (string.IsNullOrEmpty(line))
                return null;
            var percent = line.IndexOf('%');
            if (percent < 0)
                return null;

            var start = percent - 1;
            while (start >= 0 && (char.IsDigit(line[start]) || line[start] == '.'))
                start--;
            var token = line.Substring(start + 1, percent - start - 1);
            return double.TryParse(token, System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out var value)
                   && double.IsFinite(value)
                ? Math.Clamp(value, 0, 100)
                : null;
        }

        public static string? ParseDestinationLine(string? line)
        {
            if (string.IsNullOrEmpty(line))
                return null;
            var marker = line.IndexOf(DestinationMarker, StringComparison.Ordinal);
            if (marker < 0)
                return null;
            var path = line.Substring(marker + DestinationMarker.Length).Trim();
            return path.Length > 0 ? path : null;
        }

        /// <summary>The last ERROR line yt-dlp printed, cleaned up for display; null when none.</summary>
        public static string? ExtractError(string? stderr)
        {
            if (string.IsNullOrEmpty(stderr))
                return null;
            string? last = null;
            foreach (var rawLine in stderr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
                    last = line.Substring(6).Trim();
                else if (last == null && line.Length > 0)
                    last = line;
            }
            if (string.IsNullOrEmpty(last))
                return null;
            return last.Length <= 300 ? last : last.Substring(0, 300);
        }

        /// <summary>Runs a yt-dlp search and returns the parsed results.</summary>
        public async Task<List<DownloadResultItem>> SearchAsync(
            string query,
            string? proxyAddress,
            CancellationToken cancellationToken,
            string? cookieFilePath = null,
            DownloadSource source = DownloadSource.YouTube)
        {
            var ytDlp = RequirePath();
            var searchArgument = BuildSearchArgument(query, source);
            if (searchArgument.Length == 0)
                return new List<DownloadResultItem>();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var token = timeout.Token;

            var arguments = BuildSearchArguments(
                query, proxyAddress, cookieFilePath != null && File.Exists(cookieFilePath) ? cookieFilePath : null, source);

            try
            {
                using var process = Start(ytDlp, arguments, token);
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                await WaitForExitAsync(process, token).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                if (process.ExitCode != 0)
                    throw new InvalidOperationException(ExtractError(stderr) ?? "The search didn't return any results.");
                return ParseSearchResults(stdout);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The 90-second guard fired, not the user's Cancel button.
                throw new TimeoutException("The search timed out. Check your connection and try again.");
            }
        }

        /// <summary>Downloads one URL's audio into the folder and returns the saved file path.</summary>
        public async Task<string?> DownloadAsync(
            string url,
            string folder,
            string? proxyAddress,
            CancellationToken cancellationToken,
            IProgress<double>? progress = null,
            IProgress<string>? status = null,
            string? cookieFilePath = null)
        {
            var ytDlp = RequirePath();
            if (!IsHttpUrl(url, out var cleanUrl))
                throw new InvalidOperationException("That doesn't look like a web link.");
            if (string.IsNullOrWhiteSpace(folder))
                throw new InvalidOperationException("Choose a folder to save the download in first.");

            Directory.CreateDirectory(folder);

            var arguments = BuildDownloadArguments(
                cleanUrl, folder, proxyAddress, cookieFilePath != null && File.Exists(cookieFilePath) ? cookieFilePath : null);

            using var process = Start(ytDlp, arguments, cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync();
            string? destination = null;

            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var found = ParseDestinationLine(line);
                if (found != null)
                {
                    destination = found;
                    status?.Report("Downloading…");
                    continue;
                }
                var percent = ParseProgressPercent(line);
                if (percent != null)
                    progress?.Report(percent.Value);
            }
            await WaitForExitAsync(process, cancellationToken).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(ExtractError(stderr) ?? "The download didn't finish.");
            if (destination != null && File.Exists(destination))
                return destination;

            // Some extractors merge into a sidecar name; fall back to the newest audio file.
            try
            {
                return new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => f.Extension is ".m4a" or ".mp3" or ".opus" or ".ogg" or ".flac" or ".wav")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault()?.FullName;
            }
            catch
            {
                return destination;
            }
        }

        /// <summary>The full yt-dlp argument list for one search. Pure: testable without launching anything.</summary>
        public static List<string> BuildSearchArguments(string query, string? proxyAddress, string? cookieFilePath = null,
            DownloadSource source = DownloadSource.YouTube)
        {
            var arguments = new List<string>
            {
                "--flat-playlist",
                "--dump-single-json",
                "--skip-download",
                "--no-warnings"
            };
            AddProxy(arguments, proxyAddress);
            AddCookies(arguments, cookieFilePath);
            var searchArgument = BuildSearchArgument(query, source);
            if (searchArgument.Length > 0)
                arguments.Add(searchArgument);
            return arguments;
        }

        /// <summary>The full yt-dlp command line for one download. Pure: testable without launching anything.</summary>
        public static List<string> BuildDownloadArguments(
            string url,
            string folder,
            string? proxyAddress,
            string? cookieFilePath = null)
        {
            var template = Path.Combine(folder, "%(title)s.%(ext)s");
            var arguments = new List<string>
            {
                "--no-playlist",
                "--no-warnings",
                "--newline",
                "--windows-filenames",
                "--rate-limit", RateLimit,
                "-f", BestAudioFormat,
                "-o", template
            };
            AddProxy(arguments, proxyAddress);
            AddCookies(arguments, cookieFilePath);
            arguments.Add(url);
            return arguments;
        }

        /// <summary>Builds a clean file name stem ("Artist - Song", or the cleaned stem) for a
        /// freshly downloaded file, dropping video ids, "(Official Video)" notes and invalid chars.</summary>
        public static string BuildCleanFileStem(string? fileStem, string? artist, string? title)
        {
            var cleanedTitle = CleanResultTitle(title);
            var cleanArtist = CleanChannelName(artist);
            var stem = (fileStem ?? string.Empty).Trim();

            if (cleanedTitle.Length > 0)
            {
                stem = cleanArtist.Length > 0 && !MetadataCleanerService.IsUnknownArtist(cleanArtist)
                    ? $"{cleanArtist} - {MetadataCleanerService.StripArtistPrefix(cleanedTitle, cleanArtist)}"
                    : cleanedTitle;
            }
            else
            {
                var pair = MetadataCleanerService.CleanArtistAndTitle(stem, cleanArtist);
                stem = pair.Title.Length > 0
                    ? (!MetadataCleanerService.IsUnknownArtist(pair.Artist) && pair.Artist.Length > 0
                        ? $"{pair.Artist} - {pair.Title}"
                        : pair.Title)
                    : stem;
            }

            var invalid = Path.GetInvalidFileNameChars();
            stem = new string(stem.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray());
            stem = Regex.Replace(stem, @"\s+", " ").Trim().TrimEnd('.', ' ').Trim('-', '–', '—').Trim();
            if (stem.Length > 140)
                stem = stem[..140].TrimEnd('.', ' ');
            return stem.Length > 0 ? stem : "Download";
        }

        /// <summary>Gives a file Needle just downloaded a clean name in its own folder. Never
        /// overwrites another file and leaves pre-existing files untouched. Returns the resulting path.</summary>
        public static string GiveCleanFileName(string savedFile, string? artist, string? title)
        {
            if (string.IsNullOrWhiteSpace(savedFile) || !File.Exists(savedFile))
                return savedFile;

            try
            {
                var dir = Path.GetDirectoryName(savedFile);
                var ext = Path.GetExtension(savedFile);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(ext))
                    return savedFile;

                var stem = BuildCleanFileStem(Path.GetFileNameWithoutExtension(savedFile), artist, title);
                var target = Path.Combine(dir, stem + ext);
                if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(savedFile), StringComparison.OrdinalIgnoreCase))
                    return savedFile;

                for (var n = 2; n <= 100 && File.Exists(target); n++)
                    target = Path.Combine(dir, $"{stem} ({n}){ext}");
                if (File.Exists(target))
                    return savedFile;

                File.Move(savedFile, target);
                return target;
            }
            catch
            {
                return savedFile;
            }
        }

        private static readonly Regex YouTubeVideoId = new(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

        /// <summary>Picks a thumbnail URL from yt-dlp's flat-playlist JSON. Falls back to the
        /// standard YouTube thumbnail address when the video id is known and thumbnails are omitted.</summary>
        public static string ExtractThumbnailUrl(JsonElement entry, string id)
        {
            var direct = GetString(entry, "thumbnail");
            var bestFromList = string.Empty;
            var bestWidth = double.MaxValue;
            if (entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("thumbnails", out var thumbs)
                && thumbs.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in thumbs.EnumerateArray())
                {
                    var url = GetString(t, "url");
                    if (!IsHttpUrl(url, out var cleanUrl))
                        continue;
                    var width = GetDouble(t, "width");
                    // Prefer the smallest frame that is at least 320px wide (crisp on a 2x display),
                    // or the widest offered when everything is smaller.
                    if (width >= 320)
                    {
                        if (width < bestWidth)
                        {
                            bestWidth = width;
                            bestFromList = cleanUrl;
                        }
                    }
                    else if (bestFromList.Length == 0)
                    {
                        bestFromList = cleanUrl;
                    }
                }
            }

            if (YouTubeVideoId.IsMatch(id ?? string.Empty))
            {
                // i.ytimg.com's canonical hqdefault is stable and avoids signed/query expiry URLs.
                return $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";
            }

            if (bestFromList.Length > 0)
                return bestFromList;
            return IsHttpUrl(direct, out var directUrl) ? directUrl : string.Empty;
        }

        /// <summary>Pulls a YouTube video id out of a watch, share or Shorts link (pure, no network).</summary>
        public static bool TryGetYouTubeVideoId(string? url, out string videoId)
        {
            videoId = string.Empty;
            if (!IsHttpUrl(url, out var cleanUrl) || !Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri))
                return false;

            var host = uri.Host.ToLowerInvariant();
            if (host is "youtu.be" or "www.youtu.be")
            {
                var candidate = uri.AbsolutePath.Trim('/').Split('/')[0];
                if (YouTubeVideoId.IsMatch(candidate))
                {
                    videoId = candidate;
                    return true;
                }
                return false;
            }

            if (host.Contains("youtube.com", StringComparison.Ordinal))
            {
                var query = uri.Query.TrimStart('?');
                foreach (var part in query.Split('&'))
                {
                    if (!part.StartsWith("v=", StringComparison.Ordinal))
                        continue;
                    var candidate = Uri.UnescapeDataString(part[2..]);
                    if (YouTubeVideoId.IsMatch(candidate))
                    {
                        videoId = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        public static string YouTubeThumbnailUrlForId(string videoId)
            => YouTubeVideoId.IsMatch(videoId ?? string.Empty)
                ? $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg"
                : string.Empty;

        /// <summary>Loads a search-result thumbnail into the local cache. Only ever called after
        /// the user explicitly ran a search (or download) on the Download page; cached files are
        /// served from disk with zero network calls. Returns null on failure without throwing.</summary>
        public static async Task<string?> FetchThumbnailAsync(
            string? thumbnailUrl,
            string cacheDirectory,
            string? proxyAddress,
            CancellationToken cancellationToken = default)
        {
            if (!IsHttpUrl(thumbnailUrl, out var url) || string.IsNullOrWhiteSpace(cacheDirectory))
                return null;

            try
            {
                Directory.CreateDirectory(cacheDirectory);
                var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..20].ToLowerInvariant();
                foreach (var ext in new[] { ".jpg", ".png", ".webp", ".gif" })
                {
                    var cached = Path.Combine(cacheDirectory, key + ext);
                    if (File.Exists(cached) && new FileInfo(cached).Length > 0)
                        return cached;
                }

                var handler = new SocketsHttpHandler();
                var proxy = OnlineMetadataService.MakeProxy(proxyAddress);
                if (proxy != null)
                    handler.Proxy = proxy;
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Needle/1.0 (offline Windows music player)");

                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return null;
                var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    return null;
                const long maxBytes = 8L * 1024 * 1024;
                if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var memory = new MemoryStream();
                var buffer = new byte[32768];
                int read;
                while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + read > maxBytes)
                        return null;
                    memory.Write(buffer, 0, read);
                }
                var bytes = memory.ToArray();
                var extension = OnlineMetadataService.DetectImageExtension(bytes);
                if (extension == null)
                    return null;

                var target = Path.Combine(cacheDirectory, key + extension);
                var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
                    File.Move(temp, target, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    throw;
                }
                return target;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Offline, blocked or timed out: the row keeps its note placeholder.
                return null;
            }
        }

        private string RequirePath()
        {
            return ResolvePath()
                   ?? throw new InvalidOperationException(
                       "yt-dlp wasn't found. Download the single yt-dlp.exe file from "
                       + "github.com/yt-dlp/yt-dlp and put it next to Needle.exe, then try again.");
        }

        private static void AddProxy(List<string> arguments, string? proxyAddress)
        {
            var proxy = (proxyAddress ?? string.Empty).Trim();
            if (proxy.Length > 0)
            {
                arguments.Add("--proxy");
                arguments.Add(proxy);
            }
        }

        private static void AddCookies(List<string> arguments, string? cookieFilePath)
        {
            var path = (cookieFilePath ?? string.Empty).Trim();
            if (path.Length > 0)
            {
                arguments.Add("--cookies");
                arguments.Add(path);
            }
        }

        private static Process Start(string ytDlpPath, List<string> arguments, CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ytDlpPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
                startInfo.Environment[(string)entry.Key] = (string)entry.Value!;
            startInfo.Environment["PATH"] = BuildChildPath(ytDlpPath);

            var process = Process.Start(startInfo)
                          ?? throw new InvalidOperationException("yt-dlp could not be started.");
            // Cancelling kills the whole yt-dlp tree so no orphan download keeps running.
            cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch { }
            });
            return process;
        }

        /// <summary>True for a real directory yt-dlp can safely scan. Junctions and symlinks
        /// are excluded: Python can raise WinError 448 (untrusted mount point) when it
        /// traverses a junction from a normal desktop token, aborting the whole download.</summary>
        internal static bool IsUsablePathEntry(string entry)
        {
            try
            {
                return Directory.Exists(entry)
                       && (File.GetAttributes(entry) & FileAttributes.ReparsePoint) == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Builds the PATH handed to yt-dlp: its own folder first, then only usable
        /// entries, de-duplicated. The predicate is injectable for tests.</summary>
        public static string SanitizePathVariable(string? pathVariable, string? firstDirectory, Func<string, bool>? isUsable = null)
        {
            isUsable ??= IsUsablePathEntry;
            var kept = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string? dir)
            {
                var trimmed = (dir ?? string.Empty).Trim().Trim('"');
                if (trimmed.Length > 0 && seen.Add(trimmed))
                    kept.Add(trimmed);
            }

            Add(firstDirectory);
            if (!string.IsNullOrWhiteSpace(pathVariable))
            {
                foreach (var raw in pathVariable.Split(';'))
                {
                    var dir = raw.Trim().Trim('"');
                    if (dir.Length == 0 || seen.Contains(dir))
                        continue;
                    if (isUsable(dir))
                        Add(dir);
                }
            }
            return string.Join(";", kept);
        }

        /// <summary>PATH for the yt-dlp child process. An app launched from Explorer inherits
        /// the PATH snapshot from logon, which can predate tools installed since (deno,
        /// ffmpeg), so the registry User/Machine PATHs are merged in before sanitizing.</summary>
        internal static string BuildChildPath(string ytDlpPath)
        {
            var parts = new List<string>();
            var processPath = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(processPath))
                parts.Add(processPath);
            try
            {
                var user = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User);
                if (!string.IsNullOrWhiteSpace(user))
                    parts.Add(user);
            }
            catch { }
            try
            {
                var machine = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
                if (!string.IsNullOrWhiteSpace(machine))
                    parts.Add(machine);
            }
            catch { }

            return SanitizePathVariable(string.Join(";", parts), Path.GetDirectoryName(ytDlpPath));
        }

        private static async Task WaitForExitAsync(Process process, CancellationToken cancellationToken)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }

        private static string GetString(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object
                   && element.TryGetProperty(property, out var value)
                   && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private static double GetDouble(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty(property, out var value))
                return 0;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number))
                return Math.Max(0, number);
            return double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
                ? Math.Max(0, parsed)
                : 0;
        }
    }
}
