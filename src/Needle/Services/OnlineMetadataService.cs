using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Needle.Services
{
    /// <summary>A release found on MusicBrainz, offered to the user before anything is applied.</summary>
    public sealed class OnlineRelease
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public string Date { get; init; } = string.Empty;
        public string Country { get; init; } = string.Empty;
        public int TrackCount { get; init; }
        public string Detail => string.Join("  ·  ", new[] { Date, Country, TrackCount > 0 ? $"{TrackCount} tracks" : "" }.Where(s => s.Length > 0));
    }

    /// <summary>The track list of one release, used to confirm a match track by track.</summary>
    public sealed class OnlineTrack
    {
        public int Number { get; init; }
        public string Title { get; init; } = string.Empty;
    }

    public sealed class OnlineLookupFailed : Exception
    {
        public bool Offline { get; }
        public OnlineLookupFailed(string message, bool offline) : base(message) => Offline = offline;
    }

    /// <summary>
    /// The only code that talks to the network. It runs solely after the user asks for a lookup,
    /// names the app in its User-Agent, and keeps at least one second between requests.
    /// </summary>
    public sealed class OnlineMetadataService : IDisposable
    {
        private const string UserAgent = "Needle/1.0 (offline Windows music player; metadata lookup on user request)";
        private const string Api = "https://musicbrainz.org/ws/2/";
        private const string Covers = "https://coverartarchive.org";

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static DateTime _lastRequestUtc = DateTime.MinValue;

        private readonly HttpClient _http;
        private readonly string _coverCacheDirectory;

        public OnlineMetadataService(string coverCacheDirectory)
        {
            _coverCacheDirectory = coverCacheDirectory;
            Directory.CreateDirectory(_coverCacheDirectory);
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        /// <summary>Searches releases by album and artist.</summary>
        public async Task<List<OnlineRelease>> FindReleasesAsync(string album, string artist)
        {
            var query = string.IsNullOrWhiteSpace(artist)
                ? $"release:\"{Escape(album)}\""
                : $"release:\"{Escape(album)}\" AND artist:\"{Escape(artist)}\"";
            using var doc = await GetJsonAsync(Api + "release/?query=" + Uri.EscapeDataString(query) + "&fmt=json&limit=10");
            var list = new List<OnlineRelease>();
            if (!doc.RootElement.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var r in releases.EnumerateArray())
            {
                var tracks = 0;
                if (r.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
                    foreach (var m in media.EnumerateArray())
                        tracks += m.TryGetProperty("track-count", out var tc) && tc.TryGetInt32(out var n) ? n : 0;

                var releaseArtist = artist;
                if (r.TryGetProperty("artist-credit", out var credits) && credits.ValueKind == JsonValueKind.Array && credits.GetArrayLength() > 0)
                    releaseArtist = GetString(credits[0], "name") is { Length: > 0 } name ? name : artist;

                list.Add(new OnlineRelease
                {
                    Id = GetString(r, "id"),
                    Title = GetString(r, "title"),
                    Artist = releaseArtist,
                    Date = GetString(r, "date"),
                    Country = GetString(r, "country"),
                    TrackCount = tracks
                });
            }
            return list.OrderByDescending(x => x.Date).ThenByDescending(x => x.TrackCount).ToList();
        }

        /// <summary>The titles and numbers of a release's tracks.</summary>
        public async Task<List<OnlineTrack>> GetTracksAsync(string releaseId)
        {
            using var doc = await GetJsonAsync(Api + "release/" + Uri.EscapeDataString(releaseId) + "?inc=recordings+artist-credits&fmt=json");
            var list = new List<OnlineTrack>();
            if (!doc.RootElement.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
                return list;
            var number = 0;
            foreach (var m in media.EnumerateArray())
            {
                if (!m.TryGetProperty("tracks", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var t in tracks.EnumerateArray())
                {
                    number++;
                    list.Add(new OnlineTrack
                    {
                        Number = t.TryGetProperty("number", out var no) && no.ValueKind == JsonValueKind.String && int.TryParse(no.GetString(), out var parsed) ? parsed : number,
                        Title = GetString(t, "title")
                    });
                }
            }
            return list;
        }

        /// <summary>Downloads the front cover into the local cache and returns the cached file path, or null when the release has none.</summary>
        public async Task<string?> DownloadCoverAsync(string releaseId, string fileStem)
        {
            var url = $"{Covers}/release/{Uri.EscapeDataString(releaseId)}/front-500";
            await WaitTurnAsync();
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                    return null;
                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length == 0)
                    return null;

                var path = Path.Combine(_coverCacheDirectory, MakeSafeFileName(fileStem) + ".jpg");
                await File.WriteAllBytesAsync(path, bytes);
                return path;
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException)
            {
                return null;
            }
        }

        private async Task<JsonDocument> GetJsonAsync(string url)
        {
            await WaitTurnAsync();
            try
            {
                using var response = await _http.GetAsync(url);
                if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable || (int)response.StatusCode == 502 || (int)response.StatusCode == 503)
                    throw new OnlineLookupFailed("MusicBrainz is busy right now. Try again in a minute.", offline: false);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return JsonDocument.Parse("{\"releases\":[]}");
                if (!response.IsSuccessStatusCode)
                    throw new OnlineLookupFailed($"MusicBrainz answered with {(int)response.StatusCode}.", offline: false);
                await using var stream = await response.Content.ReadAsStreamAsync();
                return await JsonDocument.ParseAsync(stream);
            }
            catch (HttpRequestException)
            {
                throw new OnlineLookupFailed("Needle could not reach MusicBrainz. Check your connection and try again.", offline: true);
            }
            catch (TaskCanceledException)
            {
                throw new OnlineLookupFailed("Needle could not reach MusicBrainz in time. Check your connection and try again.", offline: true);
            }
        }

        // One request per second at most, shared by every caller.
        private static async Task WaitTurnAsync()
        {
            await Gate.WaitAsync();
            try
            {
                var wait = _lastRequestUtc.AddSeconds(1.1) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait);
                _lastRequestUtc = DateTime.UtcNow;
            }
            finally
            {
                Gate.Release();
            }
        }

        private static string GetString(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static string Escape(string s) => (s ?? "").Replace("\\", "").Replace("\"", "").Trim();

        private static string MakeSafeFileName(string s)
        {
            var chars = (s ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
            var name = new string(chars);
            return name.Length > 60 ? name[..60] : name;
        }

        public void Dispose() => _http.Dispose();
    }
}
