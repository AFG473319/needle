using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Needle.Services
{
    /// <summary>One search result offered on the download page, as reported by yt-dlp.</summary>
    public sealed class DownloadResultItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private BitmapImage? _thumbnail;

        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public string ThumbnailUrl { get; set; } = string.Empty;
        public double DurationSeconds { get; set; }

        /// <summary>Small preview picture loaded after the result list appears; null until then.</summary>
        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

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
    /// saved as a plain file in a folder the user picked, and no credentials or cookies are
    /// ever involved. yt-dlp ships next to the app (bundled at build time); if a copy is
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

        private const string SearchPrefix = "ytsearch";
        private const string DestinationMarker = "Destination:";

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

        /// <summary>Turns free text into a yt-dlp search argument. Control characters are
        /// stripped; the query is still passed as one process argument either way.</summary>
        public static string BuildSearchArgument(string? query)
        {
            var cleaned = CleanQuery(query);
            return cleaned.Length == 0 ? string.Empty : $"{SearchPrefix}{SearchResultLimit}:{cleaned}";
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

                foreach (var entry in entries.EnumerateArray())
                {
                    var title = GetString(entry, "title");
                    var id = GetString(entry, "id");
                    var url = GetString(entry, "webpage_url");
                    if (!IsHttpUrl(url, out var _) && IsHttpUrl(GetString(entry, "url"), out var directUrl))
                        url = directUrl;
                    if (!IsHttpUrl(url, out var _))
                        url = id.Length > 0 ? "https://www.youtube.com/watch?v=" + id : string.Empty;
                    if (url.Length == 0 || title.Length == 0)
                        continue;

                    var artist = GetString(entry, "uploader");
                    if (artist.Length == 0)
                        artist = GetString(entry, "channel");

                    var thumbnail = GetString(entry, "thumbnail");
                    if (!IsHttpUrl(thumbnail, out _) && entry.TryGetProperty("thumbnails", out var thumbs)
                        && thumbs.ValueKind == JsonValueKind.Array && thumbs.GetArrayLength() > 0
                        && thumbs[0].ValueKind == JsonValueKind.Object)
                        thumbnail = GetString(thumbs[0], "url");
                    // Flat YouTube search entries often carry no thumbnail; a video id still gives one.
                    if (!IsHttpUrl(thumbnail, out _) && LooksLikeYouTubeId(id))
                        thumbnail = $"https://i.ytimg.com/vi/{id}/mqdefault.jpg";
                    if (!IsHttpUrl(thumbnail, out _))
                        thumbnail = string.Empty;

                    results.Add(new DownloadResultItem
                    {
                        Title = title,
                        Artist = artist,
                        Url = url,
                        Id = id,
                        ThumbnailUrl = thumbnail,
                        DurationSeconds = GetDouble(entry, "duration")
                    });
                }
            }
            catch (JsonException)
            {
                return new List<DownloadResultItem>();
            }
            return results;
        }

        private static bool LooksLikeYouTubeId(string id)
        {
            if (id.Length != 11)
                return false;
            foreach (var c in id)
            {
                if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                    return false;
            }
            return true;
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
        public async Task<List<DownloadResultItem>> SearchAsync(string query, string? proxyAddress, CancellationToken cancellationToken)
        {
            var ytDlp = RequirePath();
            var searchArgument = BuildSearchArgument(query);
            if (searchArgument.Length == 0)
                return new List<DownloadResultItem>();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var token = timeout.Token;

            var arguments = new List<string>
            {
                "--flat-playlist",
                "--dump-single-json",
                "--skip-download",
                "--no-warnings"
            };
            AddProxy(arguments, proxyAddress);
            arguments.Add(searchArgument);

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

        /// <summary>Downloads one URL's audio into the folder and returns the saved file path.</summary>
        public async Task<string?> DownloadAsync(
            string url,
            string folder,
            string? proxyAddress,
            CancellationToken cancellationToken,
            IProgress<double>? progress = null,
            IProgress<string>? status = null)
        {
            var ytDlp = RequirePath();
            if (!IsHttpUrl(url, out var cleanUrl))
                throw new InvalidOperationException("That doesn't look like a web link.");
            if (string.IsNullOrWhiteSpace(folder))
                throw new InvalidOperationException("Choose a folder to save the download in first.");

            Directory.CreateDirectory(folder);

            var arguments = BuildDownloadArguments(cleanUrl, folder, proxyAddress);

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

        /// <summary>The full yt-dlp command line for one download. Pure: testable without launching anything.</summary>
        public static List<string> BuildDownloadArguments(string url, string folder, string? proxyAddress)
        {
            var template = Path.Combine(folder, "%(title)s [%(id)s].%(ext)s");
            var arguments = new List<string>
            {
                "--no-playlist",
                "--no-warnings",
                "--newline",
                "--rate-limit", RateLimit,
                "-f", BestAudioFormat,
                "-o", template
            };
            AddProxy(arguments, proxyAddress);
            arguments.Add(url);
            return arguments;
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
