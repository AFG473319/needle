using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;

namespace Needle.Services
{
    /// <summary>A release on MusicBrainz, offered to the user before anything is applied.</summary>
    public sealed class OnlineRelease
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public string Date { get; init; } = string.Empty;
        public string Country { get; init; } = string.Empty;
        public int TrackCount { get; init; }
        /// <summary>Where the song sits on this release; 0 when MusicBrainz does not say.</summary>
        public int TrackNumber { get; init; }
        /// <summary>Album, EP, Single or Live, followed by Compilation or Soundtrack where they apply.</summary>
        public string Kind { get; init; } = string.Empty;
        /// <summary>False when the release holds a take that only resembles the song, say a live or remastered one.</summary>
        public bool SameTake { get; init; } = true;
        /// <summary>True when one of the song's singers is credited on the recording.</summary>
        public bool SameArtist { get; init; }
        public string Status { get; init; } = string.Empty;
        public int Score { get; init; }
        /// <summary>Where this candidate came from: MusicBrainz, iTunes or YouTube Music.</summary>
        public string Source { get; init; } = "MusicBrainz";
        /// <summary>Direct cover image address for non-MusicBrainz sources; empty means Cover Art Archive by Id.</summary>
        public string CoverUrl { get; init; } = string.Empty;
        public string KindLine => Source == "MusicBrainz" ? Kind : Kind.Length > 0 ? Source + " · " + Kind : Source;
        /// <summary>Length of this take on MusicBrainz, in milliseconds; 0 when not given.</summary>
        public int RecordingLengthMs { get; init; }
        /// <summary>Seconds between the local file and this take; -1 when either length is unknown.</summary>
        public int DurationDiffSeconds { get; init; } = -1;
        /// <summary>True when the known local album name matches this release.</summary>
        public bool SameAlbum { get; init; }
        /// <summary>True when the match came from stored IDs (recording, ISRC or release) rather than text search.</summary>
        public bool ExactId { get; init; }
        public int RankPoints { get; set; }

        public string Year => Date.Length >= 4 && int.TryParse(Date.AsSpan(0, 4), out var year) ? year.ToString(CultureInfo.InvariantCulture) : string.Empty;
        public string Detail => string.Join("  ·  ", new[] { Year, TrackCount > 0 ? $"{TrackCount} tracks" : string.Empty, TrackNumber > 0 ? $"track {TrackNumber}" : string.Empty }.Where(s => s.Length > 0));
        /// <summary>Why a result may not be the song: another singer, a different take, or a very different length.</summary>
        public string Caution => string.Join("  ·  ", new[]
        {
            SameArtist ? string.Empty : "other singer",
            SameTake ? string.Empty : "different take",
            DurationDiffSeconds > 20 ? "length differs" : string.Empty
        }.Where(s => s.Length > 0));
    }

    /// <summary>The track list of one release, used to confirm a match track by track.</summary>
    public sealed class OnlineTrack
    {
        public int Number { get; init; }
        public string Title { get; init; } = string.Empty;
        public int LengthMs { get; init; }
        public string RecordingId { get; init; } = string.Empty;
    }

    /// <summary>
    /// Everything known about one local song before asking MusicBrainz: its tags plus the
    /// length, track number and stored IDs, which the ranking checks candidates against.
    /// </summary>
    public sealed class OnlineSongLookup
    {
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public string Album { get; init; } = string.Empty;
        public double DurationSeconds { get; init; }
        public int TrackNumber { get; init; }
        public string Isrc { get; init; } = string.Empty;
        public string RecordingId { get; init; } = string.Empty;
        public string ReleaseId { get; init; } = string.Empty;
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
    public sealed partial class OnlineMetadataService : IDisposable
    {
        private const string UserAgent = "Needle/1.0 (offline Windows music player; metadata lookup on user request)";
        private const string Api = "https://musicbrainz.org/ws/2/";
        private const string Covers = "https://coverartarchive.org";

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static DateTime _lastRequestUtc = DateTime.MinValue;

        private readonly HttpClient _http;
        private readonly string _coverCacheDirectory;
        private readonly string _proxyAddress;

        public OnlineMetadataService(string coverCacheDirectory, string? proxyAddress = null)
        {
            _coverCacheDirectory = coverCacheDirectory;
            _proxyAddress = (proxyAddress ?? string.Empty).Trim();
            Directory.CreateDirectory(_coverCacheDirectory);
            var handler = new SocketsHttpHandler();
            var proxy = MakeProxy(_proxyAddress);
            if (proxy != null)
                handler.Proxy = proxy;
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        /// <summary>True for an empty address (system default) or an http/https/socks5/socks5h proxy address.</summary>
        public static bool IsValidProxyAddress(string? address)
            => string.IsNullOrWhiteSpace(address) || MakeProxy(address) != null;

        internal static IWebProxy? MakeProxy(string? address)
        {
            var value = (address ?? string.Empty).Trim();
            if (value.Length == 0 || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
                return null;
            if (uri.Scheme is not ("http" or "https" or "socks5" or "socks5h") || uri.Host.Length == 0)
                return null;
            return new WebProxy(uri);
        }

        /// <summary>Text-only lookup by title and singer; see the overload taking everything known about the song.</summary>
        public Task<List<OnlineRelease>> FindSongAsync(string title, string artist, CancellationToken token = default)
            => FindSongAsync(new OnlineSongLookup { Title = title, Artist = artist }, token);

        /// <summary>Runs a song lookup on the named source ("MusicBrainz", "iTunes" or "YouTube Music").</summary>
        public Task<List<OnlineRelease>> FindSongBySourceAsync(string source, OnlineSongLookup song, CancellationToken token = default)
            => source switch
            {
                "iTunes" => FindSongITunesAsync(song, token),
                "YouTube Music" => FindSongYouTubeAsync(song, token),
                _ => FindSongAsync(song, token)
            };

        /// <summary>
        /// The releases that hold a song, best first. Stored IDs are tried first (release, then recording,
        /// then ISRC); failing those, the song is searched by title and first singer, falling back to title
        /// alone. Either way candidates are ranked against the known album, length and track number.
        /// </summary>
        public async Task<List<OnlineRelease>> FindSongAsync(OnlineSongLookup song, CancellationToken token = default)
        {
            song = CleanSongForSearch(song);
            if (IsGuid(song.ReleaseId))
            {
                var tagged = await ReleaseByIdAsync(song.ReleaseId, song, token);
                if (tagged != null)
                    return new List<OnlineRelease> { tagged };
            }

            if (IsGuid(song.RecordingId))
            {
                using var doc = await GetJsonAsync(Api + "recording/" + Uri.EscapeDataString(song.RecordingId.Trim()) + "?inc=releases+artist-credits&fmt=json", token);
                var exact = Rank(RecordingReleases(doc.RootElement, song, exact: true), song);
                if (exact.Count > 0)
                    return exact;
            }

            var isrc = CleanIsrc(song.Isrc);
            if (isrc.Length > 0)
            {
                using var doc = await GetJsonAsync(Api + "isrc/" + Uri.EscapeDataString(isrc) + "?inc=releases+artist-credits&fmt=json", token);
                var exact = Rank(Recordings(doc.RootElement, song, exact: true), song);
                if (exact.Count > 0)
                    return exact;
            }

            var list = new List<OnlineRelease>();
            var lead = ArtistNames.Lead(song.Artist);
            if (lead != "Unknown Artist")
            {
                using var doc = await GetJsonAsync(Search("recording", $"recording:\"{Escape(song.Title)}\" AND artist:\"{Escape(lead)}\""), token);
                list = Rank(Recordings(doc.RootElement, song), song);
            }
            if (list.Count == 0)
            {
                using var doc = await GetJsonAsync(Search("recording", $"recording:\"{Escape(song.Title)}\""), token);
                list = Rank(Recordings(doc.RootElement, song), song);
            }
            return list;
        }

        /// <summary>
        /// The one release named by a stored release ID, with this song's place on it, or null when the
        /// song is not on that release (a stale or wrong tag), so the caller falls back to text search.
        /// </summary>
        private async Task<OnlineRelease?> ReleaseByIdAsync(string releaseId, OnlineSongLookup song, CancellationToken token)
        {
            using var doc = await GetJsonAsync(Api + "release/" + Uri.EscapeDataString(releaseId.Trim()) + "?inc=recordings+artist-credits+release-groups&fmt=json", token);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out _))
                return null;

            var tracks = new List<OnlineTrack>();
            var trackCount = 0;
            if (root.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in media.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("tracks", out var list) || list.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (var t in list.EnumerateArray())
                    {
                        if (t.ValueKind != JsonValueKind.Object)
                            continue;
                        trackCount++;
                        var number = t.TryGetProperty("number", out var no) && no.ValueKind == JsonValueKind.String && int.TryParse(no.GetString(), out var parsed)
                            ? parsed
                            : trackCount;
                        tracks.Add(new OnlineTrack
                        {
                            Number = number,
                            Title = GetString(t, "title"),
                            LengthMs = GetInt(t, "length"),
                            RecordingId = t.TryGetProperty("recording", out var rec) ? GetString(rec, "id") : string.Empty
                        });
                    }
                }
            }

            var match = tracks.FirstOrDefault(t => IsGuid(song.RecordingId) && string.Equals(t.RecordingId, song.RecordingId.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? tracks.FirstOrDefault(t => SameTitle(t.Title, song.Title));
            if (match == null)
                return null;

            var types = new List<string>();
            if (root.TryGetProperty("release-group", out var group) && group.ValueKind == JsonValueKind.Object)
            {
                types.Add(GetString(group, "primary-type"));
                if (group.TryGetProperty("secondary-types", out var secondary) && secondary.ValueKind == JsonValueKind.Array)
                    types.AddRange(secondary.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty));
            }

            var credit = Credit(root);
            var wanted = ArtistNames.Split(song.Artist);
            var lengthMs = match.LengthMs;
            var release = new OnlineRelease
            {
                Id = GetString(root, "id"),
                Title = GetString(root, "title"),
                Artist = credit,
                Date = GetString(root, "date"),
                Country = GetString(root, "country"),
                TrackCount = trackCount,
                TrackNumber = match.Number,
                Kind = string.Join(" · ", types.Where(t => t.Length > 0)),
                SameTake = true,
                SameArtist = wanted.Count == 0 || wanted.Any(name => Fold(name).Length >= 2 && Fold(credit).Contains(Fold(name))),
                SameAlbum = KnownAlbum(song.Album).Length > 0 && Fold(GetString(root, "title")) == Fold(KnownAlbum(song.Album)),
                Status = GetString(root, "status"),
                Score = 100,
                RecordingLengthMs = lengthMs,
                DurationDiffSeconds = DiffSeconds(song.DurationSeconds, lengthMs),
                ExactId = true,
                RankPoints = 1000
            };
            return release;
        }

        /// <summary>Searches releases by album and artist, for when the album name is known.</summary>
        public async Task<List<OnlineRelease>> FindAlbumAsync(string album, string artist, CancellationToken token = default)
        {
            var query = artist.Length == 0 || artist == "Unknown Artist"
                ? $"release:\"{Escape(album)}\""
                : $"release:\"{Escape(album)}\" AND artist:\"{Escape(ArtistNames.Lead(artist))}\"";
            using var doc = await GetJsonAsync(Search("release", query), token);
            return Rank(AlbumReleases(doc.RootElement, artist), new OnlineSongLookup { Title = album, Artist = artist, Album = album });
        }

        /// <summary>The titles and numbers of a release's tracks, from whichever source offered the release.</summary>
        public Task<List<OnlineTrack>> GetTracksAsync(OnlineRelease release, CancellationToken token = default)
            => release.Source switch
            {
                "iTunes" => GetITunesTracksAsync(release, token),
                "YouTube Music" => GetYouTubeTracksAsync(release, token),
                _ => GetTracksAsync(release.Id, token)
            };

        /// <summary>The titles and numbers of a MusicBrainz release's tracks.</summary>
        public async Task<List<OnlineTrack>> GetTracksAsync(string releaseId, CancellationToken token = default)
        {
            using var doc = await GetJsonAsync(Api + "release/" + Uri.EscapeDataString(releaseId) + "?inc=recordings+artist-credits&fmt=json", token);
            var list = new List<OnlineTrack>();
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Array)
                return list;
            var number = 0;
            foreach (var m in media.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("tracks", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var t in tracks.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object)
                        continue;
                    number++;
                    list.Add(new OnlineTrack
                    {
                        Number = t.TryGetProperty("number", out var no) && no.ValueKind == JsonValueKind.String && int.TryParse(no.GetString(), out var parsed) ? parsed : number,
                        Title = GetString(t, "title"),
                        LengthMs = GetInt(t, "length"),
                        RecordingId = t.TryGetProperty("recording", out var rec) ? GetString(rec, "id") : string.Empty
                    });
                }
            }
            return list;
        }

        /// <summary>Downloads the front cover into the local cache and returns the cached file path, or null when the release has none.</summary>
        public Task<string?> DownloadCoverAsync(string releaseId, string fileStem, CancellationToken token = default)
            => DownloadImageAsync($"{Covers}/release/{Uri.EscapeDataString(releaseId)}/front-500", fileStem, token);

        /// <summary>Cover for any source: its direct image address when it has one, else Cover Art Archive by release id.</summary>
        public async Task<string?> DownloadCoverAsync(OnlineRelease release, string fileStem, CancellationToken token = default)
        {
            if (release.CoverUrl.Length == 0)
                return await DownloadCoverAsync(release.Id, fileStem, token);

            var path = await DownloadImageAsync(release.CoverUrl, fileStem, token);
            if (path != null || release.Source == "MusicBrainz")
                return path;

            // An upscaled address can be refused; the size the source offered is the fallback.
            var offered = Regex.Replace(release.CoverUrl, @"=w\d+-h\d+", "=w544-h544");
            return offered == release.CoverUrl ? null : await DownloadImageAsync(offered, fileStem, token);
        }

        private async Task<string?> DownloadImageAsync(string url, string fileStem, CancellationToken token)
        {
            await WaitTurnAsync(token);
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                    return null;
                // A captive portal can answer 200 with an HTML page; never save that as cover art.
                var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    return null;
                const long maxBytes = 10L * 1024 * 1024;
                if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
                    return null;
                await using var imageStream = await response.Content.ReadAsStreamAsync(token);
                using var imageMemory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await imageStream.ReadAsync(buffer, token)) > 0)
                {
                    if (imageMemory.Length + read > maxBytes)
                        return null;
                    imageMemory.Write(buffer, 0, read);
                }
                var bytes = imageMemory.ToArray();
                var extension = DetectImageExtension(bytes);
                if (extension == null)
                    return null;

                var path = Path.Combine(_coverCacheDirectory, MakeSafeFileName(fileStem) + extension);
                var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    await File.WriteAllBytesAsync(tempPath, bytes, token);
                    File.Move(tempPath, path, overwrite: true);
                }
                catch
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    throw;
                }
                return path;
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                return null;
            }
        }

        /// <summary>Checks the actual bytes, not just the declared Content-Type.</summary>
        internal static string? DetectImageExtension(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
            if (b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F') return ".gif";
            if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F'
                && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return ".webp";
            if (b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M') return ".bmp";
            return null;
        }

        private static string Search(string entity, string query) => Api + entity + "/?query=" + Uri.EscapeDataString(query) + "&fmt=json&limit=40";

        // Reads a response body under a hard size cap, so a misbehaving endpoint cannot exhaust memory.
        private static async Task<byte[]> ReadBoundedAsync(HttpContent content, long maxBytes, CancellationToken token, string provider)
        {
            if (content.Headers.ContentLength is long declared && declared > maxBytes)
                throw new OnlineLookupFailed($"{provider} sent a response that was too large.", offline: false);
            await using var stream = await content.ReadAsStreamAsync(token);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, token)) > 0)
            {
                if (memory.Length + read > maxBytes)
                    throw new OnlineLookupFailed($"{provider} sent a response that was too large.", offline: false);
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }

        private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken token, string provider = "MusicBrainz")
        {
            await WaitTurnAsync(token);
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.StatusCode == HttpStatusCode.ServiceUnavailable || response.StatusCode == HttpStatusCode.BadGateway)
                    throw new OnlineLookupFailed($"{provider} is busy right now. Try again in a minute.", offline: false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return JsonDocument.Parse("{\"count\":0}");
                if (!response.IsSuccessStatusCode)
                    throw new OnlineLookupFailed($"{provider} answered with {(int)response.StatusCode}.", offline: false);
                const long maxBytes = 5L * 1024 * 1024;
                if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
                    throw new OnlineLookupFailed($"{provider} sent a response that was too large.", offline: false);
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (memory.Length + read > maxBytes)
                        throw new OnlineLookupFailed($"{provider} sent a response that was too large.", offline: false);
                    memory.Write(buffer, 0, read);
                }
                memory.Position = 0;
                try
                {
                    return await JsonDocument.ParseAsync(memory, cancellationToken: token);
                }
                catch (JsonException)
                {
                    throw new OnlineLookupFailed($"{provider} sent a response that was not JSON. Try again in a minute.", offline: false);
                }
            }
            catch (HttpRequestException)
            {
                throw new OnlineLookupFailed($"Needle could not reach {provider}. Check your connection and try again.", offline: true);
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                throw new OnlineLookupFailed($"Needle could not reach {provider} in time. Check your connection and try again.", offline: true);
            }
        }

        // The search for a song answers with recordings; every release a recording appears in is a candidate.
        private static IEnumerable<OnlineRelease> Recordings(JsonElement root, OnlineSongLookup song, bool exact = false)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var recording in root.EnumerateArray())
                    foreach (var release in RecordingReleases(recording, song, exact))
                        yield return release;
                yield break;
            }

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("recordings", out var recordings) && recordings.ValueKind == JsonValueKind.Array)
            {
                foreach (var recording in recordings.EnumerateArray())
                    foreach (var release in RecordingReleases(recording, song, exact))
                        yield return release;
                yield break;
            }

            // A single-recording lookup answers with the recording itself.
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("releases", out _))
                foreach (var release in RecordingReleases(root, song, exact))
                    yield return release;
        }

        private static IEnumerable<OnlineRelease> RecordingReleases(JsonElement recording, OnlineSongLookup song, bool exact)
        {
            if (recording.ValueKind != JsonValueKind.Object)
                yield break;
            var wanted = song.Artist.Length == 0 ? new List<string>() : ArtistNames.Split(song.Artist);
            var sameTake = exact || SameTitle(GetString(recording, "title"), song.Title);
            var credit = Credit(recording);
            var sameArtist = wanted.Any(name => Fold(name).Length >= 2 && Fold(credit).Contains(Fold(name)));
            var lengthMs = GetInt(recording, "length");
            var album = KnownAlbum(song.Album);

            if (!recording.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
                yield break;

            foreach (var r in releases.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object)
                    continue;
                var tracks = 0;
                var number = 0;
                if (r.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
                    foreach (var m in media.EnumerateArray())
                    {
                        if (m.ValueKind != JsonValueKind.Object)
                            continue;
                        tracks += m.TryGetProperty("track-count", out var tc) && tc.TryGetInt32(out var n) ? n : 0;
                        if (number == 0)
                            number = TrackNumberOn(m, recording);
                    }
                if (tracks == 0 && r.TryGetProperty("track-count", out var count) && count.TryGetInt32(out var total))
                    tracks = total;

                var date = GetString(r, "date");
                if (date.Length == 0 && r.TryGetProperty("release-events", out var events) && events.ValueKind == JsonValueKind.Array && events.GetArrayLength() > 0)
                    date = GetString(events[0], "date");
                if (date.Length == 0)
                    date = GetString(recording, "first-release-date");

                var types = new List<string>();
                if (r.TryGetProperty("release-group", out var group) && group.ValueKind == JsonValueKind.Object)
                {
                    types.Add(GetString(group, "primary-type"));
                    if (group.TryGetProperty("secondary-types", out var secondary) && secondary.ValueKind == JsonValueKind.Array)
                        types.AddRange(secondary.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty));
                }

                var releaseArtist = Credit(r);
                if (releaseArtist.Length == 0 || Fold(releaseArtist) == "various artists")
                    releaseArtist = credit;

                yield return new OnlineRelease
                {
                    Id = GetString(r, "id"),
                    Title = GetString(r, "title"),
                    Artist = releaseArtist,
                    Date = date,
                    Country = GetString(r, "country"),
                    TrackCount = tracks,
                    TrackNumber = number,
                    Kind = string.Join(" · ", types.Where(t => t.Length > 0)),
                    SameTake = sameTake,
                    SameArtist = sameArtist,
                    SameAlbum = album.Length > 0 && Fold(GetString(r, "title")) == Fold(album),
                    Status = GetString(r, "status"),
                    Score = recording.TryGetProperty("score", out var score) && score.TryGetInt32(out var points) ? points : 0,
                    RecordingLengthMs = lengthMs,
                    DurationDiffSeconds = DiffSeconds(song.DurationSeconds, lengthMs),
                    ExactId = exact
                };
            }
        }

        // Where the recording sits on one medium: the entry naming it or its title when listed, else the first entry.
        private static int TrackNumberOn(JsonElement medium, JsonElement recording)
        {
            if (medium.ValueKind != JsonValueKind.Object || !medium.TryGetProperty("track", out var tracks) || tracks.ValueKind != JsonValueKind.Array || tracks.GetArrayLength() == 0)
                return 0;
            var recordingId = GetString(recording, "id");
            var title = GetString(recording, "title");
            var first = 0;
            foreach (var t in tracks.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object)
                    continue;
                var number = int.TryParse(GetString(t, "number"), out var at) ? at : 0;
                if (first == 0)
                    first = number;
                var entryId = t.TryGetProperty("recording", out var rec) ? GetString(rec, "id") : string.Empty;
                if (recordingId.Length > 0 && string.Equals(entryId, recordingId, StringComparison.OrdinalIgnoreCase))
                    return number;
                if (SameTitle(GetString(t, "title"), title))
                    return number;
            }
            return first;
        }

        private static IEnumerable<OnlineRelease> AlbumReleases(JsonElement root, string artist)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
                yield break;
            foreach (var r in releases.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object)
                    continue;
                var tracks = 0;
                if (r.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
                    foreach (var m in media.EnumerateArray())
                        tracks += m.ValueKind == JsonValueKind.Object && m.TryGetProperty("track-count", out var tc) && tc.TryGetInt32(out var n) ? n : 0;

                var types = new List<string>();
                if (r.TryGetProperty("release-group", out var group) && group.ValueKind == JsonValueKind.Object)
                {
                    types.Add(GetString(group, "primary-type"));
                    if (group.TryGetProperty("secondary-types", out var secondary) && secondary.ValueKind == JsonValueKind.Array)
                        types.AddRange(secondary.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() ?? string.Empty : string.Empty));
                }

                yield return new OnlineRelease
                {
                    Id = GetString(r, "id"),
                    Title = GetString(r, "title"),
                    Artist = Credit(r),
                    Date = GetString(r, "date"),
                    Country = GetString(r, "country"),
                    TrackCount = tracks,
                    Kind = string.Join(" · ", types.Where(t => t.Length > 0)),
                    SameTake = true,
                    SameArtist = artist.Length == 0 || ArtistNames.Split(artist).Any(name => Fold(name).Length >= 2 && Fold(Credit(r)).Contains(Fold(name))),
                    Status = GetString(r, "status")
                };
            }
        }

        /// <summary>
        /// Best first: the same take by the same singer on an official album, at the known album,
        /// length and track number. Compilations, live records, remixes and bootlegs follow,
        /// and the oldest release wins a tie.
        /// </summary>
        private static List<OnlineRelease> Rank(IEnumerable<OnlineRelease> found, OnlineSongLookup song)
            => found.Select(r => (Release: r, Points: Points(r, song)))
                    .OrderByDescending(x => x.Points)
                    .ThenBy(x => x.Release.Year.Length > 0 ? int.Parse(x.Release.Year, CultureInfo.InvariantCulture) : 9999)
                    .ThenByDescending(x => x.Release.TrackCount)
                    .Select(x => { x.Release.RankPoints = x.Points; return x.Release; })
                    .DistinctBy(r => r.Id)
                    .Take(40)
                    .ToList();

        private static int Points(OnlineRelease r, OnlineSongLookup song)
        {
            var points = r.Score / 10;
            if (r.SameTake) points += 40;
            if (r.SameArtist) points += 30;
            if (r.ExactId) points += 150;
            if (r.SameAlbum) points += 25;
            if (song.TrackNumber > 0 && r.TrackNumber > 0)
                points += r.TrackNumber == song.TrackNumber ? 15 : -10;
            if (r.DurationDiffSeconds >= 0)
                points += r.DurationDiffSeconds switch
                {
                    <= 2 => 30,
                    <= 5 => 20,
                    <= 15 => 8,
                    <= 30 => 0,
                    <= 120 => -40,
                    _ => -80
                };
            if (IsGuid(song.ReleaseId) && string.Equals(r.Id, song.ReleaseId.Trim(), StringComparison.OrdinalIgnoreCase))
                points += 300;
            points += r.Status switch { "Official" => 20, "Bootleg" => -25, "Promotion" => -10, _ => 0 };
            foreach (var type in r.Kind.Split(" · "))
                points += type switch
                {
                    "Album" => 10,
                    "EP" => 4,
                    "Single" => 2,
                    "Live" => -6,
                    "Soundtrack" => -4,
                    "Compilation" => -15,
                    "Remix" or "DJ-mix" => -10,
                    "Interview" or "Audiobook" or "Spokenword" or "Audio drama" => -200,
                    _ => 0
                };
            return points;
        }

        /// <summary>True when two titles agree once case, accents and bracketed notes are dropped.</summary>
        public static bool SongTitlesMatch(string a, string b) => SameTitle(a, b);

        /// <summary>Cleans a song lookup's title and singer of video ids, video-title decoration and
        /// repeated artist prefixes while keeping the song's stored IDs and timing hints.</summary>
        internal static OnlineSongLookup CleanSongForSearch(OnlineSongLookup song)
        {
            var pair = MetadataCleanerService.CleanArtistAndTitle(song.Title, song.Artist);
            var artist = MetadataCleanerService.IsUnknownArtist(pair.Artist) ? (song.Artist ?? string.Empty).Trim() : pair.Artist;
            var title = pair.Title.Trim().Length > 0 ? pair.Title.Trim() : (song.Title ?? string.Empty).Trim();
            return new OnlineSongLookup
            {
                Title = title,
                Artist = artist,
                Album = song.Album,
                DurationSeconds = song.DurationSeconds,
                TrackNumber = song.TrackNumber,
                Isrc = song.Isrc,
                RecordingId = song.RecordingId,
                ReleaseId = song.ReleaseId
            };
        }

        /// <summary>Builds a text search term from clean title and lead singer, naming the singer once.</summary>
        internal static string SongSearchTerm(string title, string artist)
        {
            var cleanTitle = (title ?? string.Empty).Trim();
            var lead = ArtistNames.Lead(artist ?? string.Empty);
            if (cleanTitle.Length == 0 || lead.Length == 0 || lead == "Unknown Artist" || MetadataCleanerService.IsUnknownArtist(lead))
                return cleanTitle;
            var titleFold = Fold(cleanTitle);
            var leadFold = Fold(lead);
            if (leadFold.Length > 0 && titleFold.Contains(leadFold))
                return cleanTitle;
            return (cleanTitle + " " + lead).Trim();
        }

        private static bool SameTitle(string a, string b)
        {
            var x = Fold(WithoutBrackets(a));
            var y = Fold(WithoutBrackets(b));
            return x.Length > 0 && x == y;
        }

        private static string WithoutBrackets(string s)
        {
            var text = new StringBuilder();
            var depth = 0;
            foreach (var ch in s)
            {
                if (ch == '(' || ch == '[') depth++;
                else if ((ch == ')' || ch == ']') && depth > 0) depth--;
                else if (depth == 0) text.Append(ch);
            }
            return text.ToString();
        }

        // Letters and digits only, lower case and without accents, so spellings compare equal.
        private static string Fold(string s)
        {
            // FormKD decomposes precomposed accents (Café -> Cafe); FormKC composes them back
            // and the NonSpacingMark filter then misses the accent entirely.
            var plain = s.Normalize(NormalizationForm.FormKD);
            var text = new string(plain.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && !char.IsControl(ch)).ToArray())
                .ToLowerInvariant();
            return string.Join(' ', text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        private static string Credit(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("artist-credit", out var credit)) return string.Empty;
            if (credit.ValueKind == JsonValueKind.String) return credit.GetString() ?? string.Empty;
            if (credit.ValueKind != JsonValueKind.Array) return string.Empty;
            return string.Join(", ", credit.EnumerateArray().Select(part => GetString(part, "name")).Where(n => n.Length > 0));
        }

        // One request per second at most, shared by every caller.
        private static async Task WaitTurnAsync(CancellationToken token)
        {
            await Gate.WaitAsync(token);
            try
            {
                var wait = _lastRequestUtc.AddSeconds(1.1) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, token);
                _lastRequestUtc = DateTime.UtcNow;
            }
            finally
            {
                Gate.Release();
            }
        }

        private static string GetString(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static int GetInt(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

        private static int DiffSeconds(double localSeconds, int lengthMs)
            => localSeconds > 0 && lengthMs > 0
                ? (int)Math.Round(Math.Abs(localSeconds - lengthMs / 1000.0))
                : -1;

        private static string KnownAlbum(string? album)
        {
            var value = (album ?? string.Empty).Trim();
            return value.Length == 0 || value.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase) ? string.Empty : value;
        }

        private static string CleanIsrc(string? isrc)
            => new string((isrc ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

        private static bool IsGuid(string? value) => Guid.TryParse(value, out _);

        private static string Escape(string s) => (s ?? "").Replace("\\", "").Replace("\"", "").Trim();

        private static string MakeSafeFileName(string s)
        {
            // Include a short hash of the full stem: songs whose first 60 characters match
            // used to overwrite one another's cached cover art.
            var raw = (s ?? string.Empty).Trim();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..8].ToLowerInvariant();
            var chars = raw.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
            var name = new string(chars).Trim(' ', '.');
            if (name.Length > 48) name = name[..48].TrimEnd(' ', '.');
            if (name.Length == 0) name = "cover";
            if (IsReservedFileName(name)) name = "_" + name;
            return name + "-" + hash;
        }

        private static bool IsReservedFileName(string name)
        {
            var dot = name.IndexOf('.');
            var stem = (dot < 0 ? name : name[..dot]).ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL")
                return true;
            return stem.Length == 4
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] >= '1' && stem[3] <= '9';
        }

        public void Dispose() => _http.Dispose();
    }
}
