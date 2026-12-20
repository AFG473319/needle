using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;

namespace Needle.Services
{
    /// <summary>Lyrics for one song from LRCLIB, synced (.lrc) when available, otherwise plain text.</summary>
    public sealed class OnlineLyrics
    {
        public string SyncedLyrics { get; init; } = string.Empty;
        public string PlainLyrics { get; init; } = string.Empty;
        public bool Instrumental { get; init; }
        public bool HasSynced => SyncedLyrics.Length > 0;
        public string Text => HasSynced ? SyncedLyrics : PlainLyrics;
    }

    /// <summary>
    /// LRCLIB lyrics lookups, only when the user presses the lyrics button. LRCLIB is a free
    /// public lyrics database (no key, no sign-in) with synced lyrics in .lrc format.
    /// Results are returned to the caller, which caches them locally; nothing runs automatically.
    /// </summary>
    public sealed partial class OnlineMetadataService
    {
        private const string LrcLibApi = "https://lrclib.net/api/";

        /// <summary>
        /// Lyrics for a song: an exact lookup by title, singer, album and duration first,
        /// then a text search ranked by title, singer and duration. Null when LRCLIB has none.
        /// </summary>
        public async Task<OnlineLyrics?> FindLyricsAsync(OnlineSongLookup song, CancellationToken token = default)
        {
            var title = song.Title.Trim();
            if (title.Length == 0 || title.Equals("Unknown Title", StringComparison.OrdinalIgnoreCase))
                return null;

            var lead = ArtistNames.Lead(song.Artist);
            var query = $"{LrcLibApi}get?track_name={Uri.EscapeDataString(title)}";
            if (lead != "Unknown Artist")
                query += $"&artist_name={Uri.EscapeDataString(lead)}";
            var album = KnownAlbum(song.Album);
            if (album.Length > 0)
                query += $"&album_name={Uri.EscapeDataString(album)}";
            if (song.DurationSeconds > 0)
                query += $"&duration={(int)Math.Round(song.DurationSeconds)}";

            using (var doc = await GetJsonAsync(query, token, "LRCLIB"))
            {
                var exact = ParseLyrics(doc.RootElement);
                if (exact != null)
                    return exact;
            }

            var search = (title + " " + (lead == "Unknown Artist" ? string.Empty : lead)).Trim();
            using var searchDoc = await GetJsonAsync(LrcLibApi + "search?q=" + Uri.EscapeDataString(search), token, "LRCLIB");
            // LRCLIB answers search with a plain array; anything else holds no candidates.
            if (searchDoc.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            OnlineLyrics? best = null;
            var bestScore = 0;
            foreach (var candidate in searchDoc.RootElement.EnumerateArray())
            {
                var parsed = ParseLyrics(candidate);
                if (parsed == null)
                    continue;
                var score = 0;
                if (SameTitle(GetString(candidate, "trackName"), title))
                    score += 50;
                var credit = GetString(candidate, "artistName");
                var wanted = ArtistNames.Split(song.Artist);
                if (wanted.Any(name => Fold(name).Length >= 2 && Fold(credit).Contains(Fold(name))))
                    score += 30;
                var candidateDuration = GetDouble(candidate, "duration");
                if (song.DurationSeconds > 0 && candidateDuration > 0)
                {
                    var diff = Math.Abs(song.DurationSeconds - candidateDuration);
                    if (diff <= 2) score += 30;
                    else if (diff <= 10) score += 10;
                    else if (diff > 30) score -= 50;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = parsed;
                }
            }
            return bestScore >= 50 ? best : null;
        }

        private static OnlineLyrics? ParseLyrics(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var synced = GetString(root, "syncedLyrics").Trim();
            var plain = GetString(root, "plainLyrics").Trim();
            var instrumental = root.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True;
            if (synced.Length == 0 && plain.Length == 0 && !instrumental)
                return null;
            return new OnlineLyrics { SyncedLyrics = synced, PlainLyrics = plain, Instrumental = instrumental };
        }

        private static double GetDouble(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;
    }
}
