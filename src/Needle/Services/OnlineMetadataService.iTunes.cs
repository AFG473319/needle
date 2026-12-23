using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;

namespace Needle.Services
{
    /// <summary>
    /// iTunes Search API lookups, offered alongside MusicBrainz when the user chooses them
    /// (or presses the bulk fallback). No key or sign-in; results are ranked exactly like
    /// MusicBrainz candidates, against album, length and track number.
    /// </summary>
    public sealed partial class OnlineMetadataService
    {
        private const string ITunesApi = "https://itunes.apple.com/";

        /// <summary>The collections holding a song on iTunes, best first.</summary>
        public async Task<List<OnlineRelease>> FindSongITunesAsync(OnlineSongLookup song, CancellationToken token = default)
        {
            song = CleanSongForSearch(song);
            var term = SongSearchTerm(song.Title, song.Artist);
            if (term.Length == 0)
                return new List<OnlineRelease>();

            var url = ITunesApi + "search?term=" + Uri.EscapeDataString(term) + "&entity=song&media=music&limit=25";
            using var doc = await GetJsonAsync(url, token, "iTunes");
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return new List<OnlineRelease>();

            var found = new List<OnlineRelease>();
            var index = 0;
            foreach (var r in results.EnumerateArray())
            {
                index++;
                var album = GetString(r, "collectionName");
                var collectionId = RawText(r, "collectionId");
                if (album.Length == 0 || collectionId.Length == 0 || GetString(r, "trackName").Length == 0)
                    continue;

                var lengthMs = GetInt(r, "trackTimeMillis");
                var artist = GetString(r, "collectionArtistName");
                if (artist.Length == 0)
                    artist = GetString(r, "artistName");
                found.Add(new OnlineRelease
                {
                    Id = "itunes:" + collectionId,
                    Title = album,
                    Artist = artist,
                    Date = GetString(r, "releaseDate"),
                    TrackCount = GetInt(r, "trackCount"),
                    TrackNumber = GetInt(r, "trackNumber"),
                    Kind = GetString(r, "collectionType"),
                    SameTake = SameTitle(GetString(r, "trackName"), song.Title),
                    SameArtist = ArtistMatches(GetString(r, "artistName"), song),
                    SameAlbum = KnownAlbum(song.Album).Length > 0 && Fold(album) == Fold(KnownAlbum(song.Album)),
                    Score = Math.Max(10, 100 - index * 4),
                    RecordingLengthMs = lengthMs,
                    DurationDiffSeconds = DiffSeconds(song.DurationSeconds, lengthMs),
                    Source = "iTunes",
                    CoverUrl = UpscaleArtwork(GetString(r, "artworkUrl100"))
                });
            }
            return Rank(found, song);
        }

        /// <summary>Collections matching an album name on iTunes, best first.</summary>
        public async Task<List<OnlineRelease>> FindAlbumITunesAsync(string album, string artist, CancellationToken token = default)
        {
            var term = (album + " " + ArtistNames.Lead(artist)).Trim();
            if (term.Length == 0)
                return new List<OnlineRelease>();

            var url = ITunesApi + "search?term=" + Uri.EscapeDataString(term) + "&entity=album&media=music&limit=25";
            using var doc = await GetJsonAsync(url, token, "iTunes");
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return new List<OnlineRelease>();

            var context = new OnlineSongLookup { Title = album, Artist = artist, Album = album };
            var found = new List<OnlineRelease>();
            var index = 0;
            foreach (var r in results.EnumerateArray())
            {
                index++;
                var name = GetString(r, "collectionName");
                var collectionId = RawText(r, "collectionId");
                if (name.Length == 0 || collectionId.Length == 0)
                    continue;

                var artistName = GetString(r, "artistName");
                found.Add(new OnlineRelease
                {
                    Id = "itunes:" + collectionId,
                    Title = name,
                    Artist = artistName,
                    Date = GetString(r, "releaseDate"),
                    TrackCount = GetInt(r, "trackCount"),
                    Kind = GetString(r, "collectionType"),
                    SameTake = SameTitle(name, album),
                    SameArtist = ArtistMatches(artistName, context),
                    SameAlbum = SameTitle(name, album),
                    Score = Math.Max(10, 100 - index * 4),
                    Source = "iTunes",
                    CoverUrl = UpscaleArtwork(GetString(r, "artworkUrl100"))
                });
            }
            return Rank(found, context);
        }

        private async Task<List<OnlineTrack>> GetITunesTracksAsync(OnlineRelease release, CancellationToken token)
        {
            var id = release.Id.StartsWith("itunes:", StringComparison.OrdinalIgnoreCase) ? release.Id["itunes:".Length..] : release.Id;
            var url = ITunesApi + "lookup?id=" + Uri.EscapeDataString(id) + "&entity=song&limit=200";
            using var doc = await GetJsonAsync(url, token, "iTunes");
            var list = new List<OnlineTrack>();
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var r in results.EnumerateArray())
            {
                if (GetString(r, "wrapperType") != "track" || GetString(r, "trackName").Length == 0)
                    continue;
                list.Add(new OnlineTrack
                {
                    Number = GetInt(r, "trackNumber") > 0 ? GetInt(r, "trackNumber") : list.Count + 1,
                    Title = GetString(r, "trackName"),
                    LengthMs = GetInt(r, "trackTimeMillis"),
                    RecordingId = RawText(r, "trackId")
                });
            }
            return list.OrderBy(t => t.Number).ToList();
        }

        private static bool ArtistMatches(string credit, OnlineSongLookup song)
        {
            var wanted = ArtistNames.Split(song.Artist);
            if (wanted.Count == 0)
                return true;
            var folded = Fold(credit);
            return wanted.Any(name => Fold(name).Length >= 2 && folded.Contains(Fold(name)));
        }

        private static string RawText(JsonElement e, string name)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
                return string.Empty;
            return v.ValueKind == JsonValueKind.Number ? v.GetRawText() : GetString(e, name);
        }

        private static string UpscaleArtwork(string url)
            => url.Contains("100x100bb.jpg") ? url.Replace("100x100bb.jpg", "1000x1000bb.jpg") : url;
    }
}
