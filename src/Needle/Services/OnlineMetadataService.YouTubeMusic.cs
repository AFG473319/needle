using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;

namespace Needle.Services
{
    /// <summary>
    /// YouTube Music lookups through the unofficial innertube web-client API, used only when the
    /// user explicitly chooses this source (or the bulk fallback button). There is no official
    /// YouTube Music API, so this can break or be refused at any time; failures are reported
    /// clearly and nothing is retried aggressively. The API key and client version are read
    /// from the public web page at runtime, as other clients do, and cached for this instance.
    /// </summary>
    public sealed partial class OnlineMetadataService
    {
        private const string YouTubeSongsParams = "EgWKAQIIAWoMEA4QChADEAQQCRAF";
        private const string YouTubeAlbumsParams = "EgWKAQIYAWoMEA4QChADEAQQCRAF";
        private const string YouTubeHome = "https://music.youtube.com/?hl=en&gl=US";

        private string? _youTubeApiKey;
        private string _youTubeClientVersion = "1.20240101.01.00";

        /// <summary>The albums holding a song on YouTube Music, best first.</summary>
        public async Task<List<OnlineRelease>> FindSongYouTubeAsync(OnlineSongLookup song, CancellationToken token = default)
        {
            song = CleanSongForSearch(song);
            var term = SongSearchTerm(song.Title, song.Artist);
            if (term.Length == 0)
                return new List<OnlineRelease>();

            using var doc = await SearchYouTubeAsync(term, YouTubeSongsParams, token);
            return Rank(YouTubeCandidates(doc.RootElement, song, byAlbum: false), song);
        }

        /// <summary>Albums matching an album name on YouTube Music, best first.</summary>
        public async Task<List<OnlineRelease>> FindAlbumYouTubeAsync(string album, string artist, CancellationToken token = default)
        {
            var term = (album + " " + ArtistNames.Lead(artist)).Trim();
            if (term.Length == 0)
                return new List<OnlineRelease>();

            var context = new OnlineSongLookup { Title = album, Artist = artist, Album = album };
            using var doc = await SearchYouTubeAsync(term, YouTubeAlbumsParams, token);
            return Rank(YouTubeCandidates(doc.RootElement, context, byAlbum: true), context);
        }

        private async Task<List<OnlineTrack>> GetYouTubeTracksAsync(OnlineRelease release, CancellationToken token)
        {
            var id = release.Id.StartsWith("yt:", StringComparison.OrdinalIgnoreCase) ? release.Id[3..] : release.Id;
            if (id.Length == 0 || id.StartsWith("video:", StringComparison.OrdinalIgnoreCase))
                return new List<OnlineTrack>();

            var body = YouTubeBody($"\"browseId\":{JsonSerializer.Serialize(id)}");
            using var doc = await PostYouTubeAsync("browse", body, token);
            var tracks = new List<OnlineTrack>();
            foreach (var item in CollectYouTubeItems(doc.RootElement, twoRow: false))
            {
                var title = YouTubeTrackTitle(item);
                if (title.Length == 0)
                    continue;
                tracks.Add(new OnlineTrack
                {
                    Number = tracks.Count + 1,
                    Title = title,
                    LengthMs = ParseYouTubeDuration(FixedColumnText(item)),
                    RecordingId = FindWatchVideoId(item)
                });
            }
            return tracks;
        }

        private async Task<JsonDocument> SearchYouTubeAsync(string query, string parameters, CancellationToken token)
        {
            var body = YouTubeBody($"\"query\":{JsonSerializer.Serialize(query)},\"params\":\"{parameters}\"");
            return await PostYouTubeAsync("search", body, token);
        }

        private string YouTubeBody(string extra)
            => $"{{\"context\":{{\"client\":{{\"clientName\":\"WEB_REMIX\",\"clientVersion\":{JsonSerializer.Serialize(_youTubeClientVersion)},\"hl\":\"en\",\"gl\":\"US\"}}}},{extra}}}";

        private async Task<JsonDocument> PostYouTubeAsync(string endpoint, string body, CancellationToken token)
        {
            var key = await EnsureYouTubeKeyAsync(token);
            await WaitTurnAsync(token);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"https://music.youtube.com/youtubei/v1/{endpoint}?key={Uri.EscapeDataString(key)}&prettyPrint=false");
                request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", key);
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                    throw new OnlineLookupFailed($"YouTube Music answered with {(int)response.StatusCode}. It may be limiting lookups right now.", offline: false);
                var bytes = await ReadBoundedAsync(response.Content, 5L * 1024 * 1024, token, "YouTube Music");
                return JsonDocument.Parse(bytes);
            }
            catch (HttpRequestException)
            {
                throw new OnlineLookupFailed("Needle could not reach YouTube Music. Check your connection and try again.", offline: true);
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                throw new OnlineLookupFailed("Needle could not reach YouTube Music in time. Check your connection and try again.", offline: true);
            }
        }

        private async Task<string> EnsureYouTubeKeyAsync(CancellationToken token)
        {
            if (_youTubeApiKey != null)
                return _youTubeApiKey;

            await WaitTurnAsync(token);
            string html;
            try
            {
                // A dedicated cookieless client: with a browser user agent and no cookies sent back,
                // consent regions follow the redirect chain to the real homepage (with cookies the
                // pending-consent cookie makes the consent endpoint serve its form instead).
                using var handler = new SocketsHttpHandler { UseCookies = false };
                var proxy = MakeProxy(_proxyAddress);
                if (proxy != null)
                    handler.Proxy = proxy;
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                using var request = new HttpRequestMessage(HttpMethod.Get, YouTubeHome);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
                request.Headers.TryAddWithoutValidation("Accept", "*/*");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                    throw new OnlineLookupFailed("YouTube Music is unavailable right now. Try MusicBrainz or iTunes.", offline: false);
                var bytes = await ReadBoundedAsync(response.Content, 10L * 1024 * 1024, token, "YouTube Music");
                html = Encoding.UTF8.GetString(bytes);
            }
            catch (HttpRequestException)
            {
                throw new OnlineLookupFailed("Needle could not reach YouTube Music. Check your connection and try again.", offline: true);
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                throw new OnlineLookupFailed("Needle could not reach YouTube Music in time. Check your connection and try again.", offline: true);
            }

            var key = Regex.Match(html, "\"INNERTUBE_API_KEY\":\"([^\"]+)\"");
            if (!key.Success)
                throw new OnlineLookupFailed("YouTube Music lookup is unavailable right now (its page layout changed). Try MusicBrainz or iTunes.", offline: false);
            _youTubeApiKey = key.Groups[1].Value;

            var version = Regex.Match(html, "\"clientVersion\":\"([0-9][^\"]*)\"");
            if (version.Success)
                _youTubeClientVersion = version.Groups[1].Value;
            return _youTubeApiKey;
        }

        // ---- parsing -------------------------------------------------------------

        private sealed class YouTubeCandidate
        {
            public string ReleaseTitle = string.Empty;
            public string ReleaseId = string.Empty;
            public string ReleaseArtist = string.Empty;
            public string Kind = string.Empty;
            public string Year = string.Empty;
            public string SongTitle = string.Empty;
            public int DurationMs;
            public string CoverUrl = string.Empty;
            public bool IsAlbum;
        }

        private static List<OnlineRelease> YouTubeCandidates(JsonElement root, OnlineSongLookup song, bool byAlbum)
        {
            var found = new List<OnlineRelease>();
            var index = 0;
            foreach (var item in CollectYouTubeItems(root, twoRow: null))
            {
                index++;
                var candidate = ParseYouTubeItem(item, out var isTwoRow);
                if (candidate == null)
                    continue;
                // Song rows without an album cannot fill an album name; album rows always can be offered.
                if (!candidate.IsAlbum && candidate.ReleaseTitle.Length == 0)
                    continue;

                var sameTake = byAlbum
                    ? SameTitle(candidate.ReleaseTitle, song.Title)
                    : !candidate.IsAlbum && SameTitle(candidate.SongTitle, song.Title);
                found.Add(new OnlineRelease
                {
                    Id = "yt:" + (candidate.ReleaseId.Length > 0 ? candidate.ReleaseId : candidate.SongTitle),
                    Title = candidate.ReleaseTitle,
                    Artist = candidate.ReleaseArtist.Length > 0 ? candidate.ReleaseArtist : song.Artist,
                    Date = candidate.Year,
                    Kind = candidate.Kind,
                    SameTake = sameTake,
                    SameArtist = ArtistMatches(candidate.ReleaseArtist, song),
                    SameAlbum = KnownAlbum(song.Album).Length > 0 && Fold(candidate.ReleaseTitle) == Fold(KnownAlbum(song.Album)),
                    Score = Math.Max(10, 100 - index * 4),
                    RecordingLengthMs = candidate.DurationMs,
                    DurationDiffSeconds = DiffSeconds(song.DurationSeconds, candidate.DurationMs),
                    Source = "YouTube Music",
                    CoverUrl = candidate.CoverUrl
                });
                _ = isTwoRow;
            }
            return found;
        }

        private static YouTubeCandidate? ParseYouTubeItem(JsonElement item, out bool isTwoRow)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                isTwoRow = false;
                return null;
            }
            isTwoRow = item.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.Object
                       && item.TryGetProperty("subtitle", out _)
                       && !item.TryGetProperty("flexColumns", out _);
            return isTwoRow ? ParseTwoRow(item) : ParseResponsive(item);
        }

        private static YouTubeCandidate? ParseResponsive(JsonElement item)
        {
            var columns = Child(item, "flexColumns");
            if (columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() == 0)
                return null;

            var title = RunText(ColumnRuns(columns, 0), 0);
            if (title.Length == 0)
                return null;

            var artists = new List<string>();
            var albumName = string.Empty;
            var albumId = string.Empty;
            var typeWord = string.Empty;
            var year = string.Empty;
            var durationMs = 0;
            foreach (var run in ColumnRuns(columns, 1))
            {
                var text = GetString(run, "text");
                if (text.Trim() == "•" || text.Length == 0)
                    continue;
                var browseId = NavString(run, "navigationEndpoint", "browseEndpoint", "browseId");
                var playlistId = NavString(run, "navigationEndpoint", "watchPlaylistEndpoint", "playlistId");
                if (browseId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase) || browseId.Contains("release_detail"))
                {
                    albumName = text;
                    albumId = browseId;
                }
                else if (playlistId.StartsWith("OLAK", StringComparison.OrdinalIgnoreCase) && albumName.Length == 0)
                {
                    albumName = text;
                    albumId = playlistId;
                }
                else if (browseId.Length > 0)
                    artists.Add(text);
                else if (ParseYouTubeDuration(text) > 0)
                    durationMs = ParseYouTubeDuration(text);
                else if (Regex.IsMatch(text.Trim(), @"^\d{4}$"))
                    year = text.Trim();
                else if (typeWord.Length == 0 && artists.Count == 0 && albumName.Length == 0 && IsYouTubeTypeWord(text))
                    typeWord = text.Trim();
                else
                    artists.Add(text);
            }

            if (durationMs == 0)
                durationMs = ParseYouTubeDuration(FixedColumnText(item));

            var itemBrowseId = NavString(item, "navigationEndpoint", "browseEndpoint", "browseId");
            var isAlbum = typeWord is "Album" or "Single" or "EP"
                          || (FindWatchVideoId(item).Length == 0 && itemBrowseId.StartsWith("MPRE", StringComparison.OrdinalIgnoreCase));
            var cover = LargestThumbnail(item);
            if (isAlbum)
            {
                return new YouTubeCandidate
                {
                    ReleaseTitle = title,
                    ReleaseId = albumId.Length > 0 ? albumId : itemBrowseId,
                    ReleaseArtist = string.Join(", ", artists),
                    Kind = typeWord,
                    Year = year,
                    CoverUrl = cover,
                    IsAlbum = true
                };
            }

            return new YouTubeCandidate
            {
                ReleaseTitle = albumName,
                ReleaseId = albumId,
                ReleaseArtist = string.Join(", ", artists),
                Kind = typeWord,
                Year = year,
                SongTitle = title,
                DurationMs = durationMs,
                CoverUrl = cover
            };
        }

        private static YouTubeCandidate? ParseTwoRow(JsonElement item)
        {
            var title = RunText(RunsOf(Child(item, "title")), 0);
            if (title.Length == 0)
                return null;

            var typeWord = string.Empty;
            var artist = string.Empty;
            var year = string.Empty;
            foreach (var run in RunsOf(Child(item, "subtitle")))
            {
                var text = GetString(run, "text");
                if (text.Trim() == "•" || text.Length == 0)
                    continue;
                if (typeWord.Length == 0 && IsYouTubeTypeWord(text))
                    typeWord = text.Trim();
                else if (Regex.IsMatch(text.Trim(), @"^\d{4}$"))
                    year = text.Trim();
                else if (artist.Length == 0)
                    artist = text;
            }

            return new YouTubeCandidate
            {
                ReleaseTitle = title,
                ReleaseId = NavString(item, "navigationEndpoint", "browseEndpoint", "browseId"),
                ReleaseArtist = artist,
                Kind = typeWord,
                Year = year,
                CoverUrl = LargestThumbnail(item),
                IsAlbum = true
            };
        }

        private static List<JsonElement> CollectYouTubeItems(JsonElement root, bool? twoRow)
        {
            var items = new List<JsonElement>();
            Collect(root, twoRow, items);
            return items;

            static void Collect(JsonElement el, bool? wantTwoRow, List<JsonElement> into)
            {
                if (el.ValueKind == JsonValueKind.Object)
                {
                    if (wantTwoRow != true && el.TryGetProperty("musicResponsiveListItemRenderer", out var responsive))
                    {
                        if (responsive.ValueKind == JsonValueKind.Object)
                        {
                            into.Add(responsive.Clone());
                            return;
                        }
                    }
                    if (wantTwoRow != false && el.TryGetProperty("musicTwoRowItemRenderer", out var two))
                    {
                        if (two.ValueKind == JsonValueKind.Object)
                        {
                            into.Add(two.Clone());
                            return;
                        }
                    }
                    foreach (var prop in el.EnumerateObject())
                        Collect(prop.Value, wantTwoRow, into);
                }
                else if (el.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in el.EnumerateArray())
                        Collect(child, wantTwoRow, into);
                }
            }
        }

        private static string YouTubeTrackTitle(JsonElement item)
        {
            var columns = Child(item, "flexColumns");
            var runs = ColumnRuns(columns, 0).ToList();
            if (runs.Count == 0)
                return string.Empty;
            // Album rows may start with a printed number ("1", ".", title).
            if (runs.Count >= 3 && int.TryParse(GetString(runs[0], "text").Trim(), out _) && GetString(runs[1], "text").Trim() is "." or "")
                return string.Concat(runs.Skip(2).Select(r => GetString(r, "text"))).Trim();
            return GetString(runs[0], "text").Trim();
        }

        private static string FixedColumnText(JsonElement item)
        {
            var fixedColumns = Child(item, "fixedColumns");
            if (fixedColumns.ValueKind != JsonValueKind.Array || fixedColumns.GetArrayLength() == 0)
                return string.Empty;
            var last = fixedColumns[fixedColumns.GetArrayLength() - 1];
            var renderer = Child(last, "musicResponsiveListItemFixedColumnRenderer");
            return RunText(RunsOf(Child(renderer, "text")), 0);
        }

        private static IEnumerable<JsonElement> ColumnRuns(JsonElement columns, int index)
        {
            if (columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() <= index)
                return Enumerable.Empty<JsonElement>();
            var renderer = Child(columns[index], "musicResponsiveListItemFlexColumnRenderer");
            return RunsOf(Child(renderer, "text")).ToList();
        }

        private static IEnumerable<JsonElement> RunsOf(JsonElement textHolder)
        {
            if (textHolder.ValueKind == JsonValueKind.Object
                && textHolder.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                return runs.EnumerateArray().Select(r => r.Clone()).ToList();
            return Enumerable.Empty<JsonElement>();
        }

        private static string RunText(IEnumerable<JsonElement> runs, int index)
        {
            var run = runs.ElementAtOrDefault(index);
            return run.ValueKind == JsonValueKind.Object ? GetString(run, "text") : string.Empty;
        }

        private static JsonElement Child(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.Clone() : default;

        private static string NavString(JsonElement e, params string[] path)
        {
            var current = e;
            foreach (var part in path)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
                    return string.Empty;
            }
            return current.ValueKind == JsonValueKind.String ? current.GetString() ?? string.Empty : string.Empty;
        }

        private static string FindWatchVideoId(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("watchEndpoint", out var watch) && watch.ValueKind == JsonValueKind.Object)
                {
                    var id = GetString(watch, "videoId");
                    if (id.Length > 0)
                        return id;
                }
                foreach (var prop in e.EnumerateObject())
                {
                    var found = FindWatchVideoId(prop.Value);
                    if (found.Length > 0)
                        return found;
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in e.EnumerateArray())
                {
                    var found = FindWatchVideoId(child);
                    if (found.Length > 0)
                        return found;
                }
            }
            return string.Empty;
        }

        private static string LargestThumbnail(JsonElement item)
        {
            var best = string.Empty;
            long bestSize = 0;
            Visit(item);

            return best.Length == 0 ? string.Empty : Regex.Replace(best, @"=w\d+-h\d+", "=w1000-h1000");

            void Visit(JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.Object)
                {
                    if (el.TryGetProperty("thumbnails", out var thumbs) && thumbs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in thumbs.EnumerateArray())
                        {
                            var size = (long)GetInt(t, "width") * GetInt(t, "height");
                            if (size >= bestSize && GetString(t, "url").Length > 0)
                            {
                                bestSize = size;
                                best = GetString(t, "url");
                            }
                        }
                        return;
                    }
                    foreach (var prop in el.EnumerateObject())
                        Visit(prop.Value);
                }
                else if (el.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in el.EnumerateArray())
                        Visit(child);
                }
            }
        }

        private static int ParseYouTubeDuration(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || !Regex.IsMatch(text.Trim(), @"^\d+:\d{2}(:\d{2})?$"))
                return 0;
            var parts = text.Trim().Split(':');
            long seconds = 0;
            foreach (var part in parts)
            {
                if (!long.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
                    return 0;
                seconds = seconds * 60 + value;
                if (seconds > int.MaxValue / 1000L)
                    return 0;
            }
            return (int)(seconds * 1000);
        }

        private static bool IsYouTubeTypeWord(string text)
            => text.Trim() is "Song" or "Video" or "Album" or "Single" or "EP" or "Podcast" or "Playlist" or "Profile" or "Artist";
    }
}
