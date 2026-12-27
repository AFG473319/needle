using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Needle.Models;

namespace Needle.Services
{
    public sealed class WrappedService
    {
        private readonly DatabaseService _db;

        private static double SafeSeconds(double value) => double.IsFinite(value) && value > 0 ? value : 0;

        public WrappedService(DatabaseService db)
        {
            _db = db;
        }

        public List<int> GetAvailableYears() => _db.GetAvailableHistoryYears();

        /// <param name="resolve">Gives the title, artist and album shown in the library for a track path, so edits and cleaning are reflected here.</param>
        public WrappedReport BuildReport(WrappedRangeType rangeType, int year, int month, Func<string, (string Title, string Artist, string Album)>? resolve = null)
        {
            year = Math.Clamp(year, 1, 9998);
            DateTime localStart;
            DateTime localEnd;
            string label;

            if (rangeType == WrappedRangeType.Year)
            {
                localStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
                localEnd = localStart.AddYears(1);
                label = year.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                int safeMonth = Math.Clamp(month, 1, 12);
                localStart = new DateTime(year, safeMonth, 1, 0, 0, 0, DateTimeKind.Local);
                localEnd = localStart.AddMonths(1);
                label = localStart.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            }

            var entries = _db.GetPlayHistory(localStart.ToUniversalTime(), localEnd.ToUniversalTime());

            var report = new WrappedReport
            {
                PeriodLabel = label,
                RangeType = rangeType,
                Year = year,
                Month = Math.Clamp(month, 1, 12),
                TotalPlays = entries.Count,
                TotalListenedSeconds = entries.Sum(e => SafeSeconds(e.ListenedSeconds))
            };

            if (entries.Count == 0)
                return report;

            // History rows keep the names from the day they were played; the library's current names win when the track still exists.
            if (resolve != null)
                entries = entries.Select(e =>
                {
                    try
                    {
                        var (title, artist, album) = resolve(e.TrackPath);
                        if (title == null) return e;
                        return new PlayHistoryEntry
                        {
                            TrackPath = e.TrackPath, Title = title, Artist = artist, Album = album,
                            DurationSeconds = e.DurationSeconds, ListenedSeconds = e.ListenedSeconds, PlayedAtUtc = e.PlayedAtUtc
                        };
                    }
                    catch { return e; }
                }).ToList();

            report.TopTracks = BuildTopTracks(entries, 5);
            report.TopArtists = BuildTopArtists(entries, 5);
            report.TopAlbums = BuildTopAlbums(entries, 5);
            report.LongestStreakDays = CalculateLongestStreak(entries);

            var topHour = entries
                .GroupBy(e => SafeToLocal(e.PlayedAtUtc).Hour)
                .OrderByDescending(g => g.Sum(x => SafeSeconds(x.ListenedSeconds)))
                .First();
            report.TopHourLabel = DateTime.Today.AddHours(topHour.Key).ToString("h tt", CultureInfo.InvariantCulture);

            var topDay = entries
                .GroupBy(e => SafeToLocal(e.PlayedAtUtc).DayOfWeek)
                .OrderByDescending(g => g.Sum(x => SafeSeconds(x.ListenedSeconds)))
                .First();
            report.TopDayLabel = topDay.Key.ToString();

            return report;
        }

        private static List<RankedItem> BuildTopTracks(List<PlayHistoryEntry> entries, int take)
        {
            var grouped = entries
                .GroupBy(e => e.TrackPath, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Title = g.First().Title,
                    Artist = g.First().Artist,
                    Plays = g.Count(),
                    Seconds = g.Sum(x => SafeSeconds(x.ListenedSeconds))
                })
                .OrderByDescending(x => x.Plays)
                .ThenByDescending(x => x.Seconds)
                .Take(take)
                .ToList();

            double max = grouped.Count > 0 ? Math.Max(1, grouped[0].Plays) : 1;
            return grouped.Select((x, i) => new RankedItem
            {
                Rank = i + 1,
                Title = x.Title,
                Subtitle = x.Artist,
                PlayCount = x.Plays,
                ListenedSeconds = x.Seconds,
                BarFraction = x.Plays / max
            }).ToList();
        }

        private static List<RankedItem> BuildTopArtists(List<PlayHistoryEntry> entries, int take)
        {
            // A song with several singers counts for each of them.
            var grouped = entries
                .SelectMany(e => ArtistNames.Split(e.Artist).DefaultIfEmpty("Unknown Artist").Select(name => (name, entry: e)))
                .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Artist = g.Key,
                    Plays = g.Count(),
                    Seconds = g.Sum(x => SafeSeconds(x.entry.ListenedSeconds))
                })
                .OrderByDescending(x => x.Seconds)
                .ThenByDescending(x => x.Plays)
                .Take(take)
                .ToList();

            double max = grouped.Count > 0 ? Math.Max(1, grouped[0].Seconds) : 1;
            return grouped.Select((x, i) => new RankedItem
            {
                Rank = i + 1,
                Title = x.Artist,
                Subtitle = string.Empty,
                PlayCount = x.Plays,
                ListenedSeconds = x.Seconds,
                BarFraction = x.Seconds / max
            }).ToList();
        }

        private static List<RankedItem> BuildTopAlbums(List<PlayHistoryEntry> entries, int take)
        {
            var grouped = entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Album)
                         && !e.Album.Trim().Equals("Unknown Album", StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => $"{e.Album}||{e.Artist}", StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Album = g.First().Album,
                    Artist = g.First().Artist,
                    Plays = g.Count(),
                    Seconds = g.Sum(x => SafeSeconds(x.ListenedSeconds))
                })
                .OrderByDescending(x => x.Seconds)
                .ThenByDescending(x => x.Plays)
                .Take(take)
                .ToList();

            double max = grouped.Count > 0 ? Math.Max(1, grouped[0].Seconds) : 1;
            return grouped.Select((x, i) => new RankedItem
            {
                Rank = i + 1,
                Title = x.Album,
                Subtitle = x.Artist,
                PlayCount = x.Plays,
                ListenedSeconds = x.Seconds,
                BarFraction = x.Seconds / max
            }).ToList();
        }

        private static DateTime SafeToLocal(DateTime utc)
        {
            try { return utc.ToLocalTime(); }
            catch
            {
                // Extreme timestamps can overflow the local conversion; fall back to UTC.
                var kind = utc.Kind == DateTimeKind.Local ? DateTimeKind.Utc : utc.Kind;
                try { return DateTime.SpecifyKind(utc, kind); } catch { return utc; }
            }
        }

        private static int CalculateLongestStreak(List<PlayHistoryEntry> entries)
        {
            var days = entries
                .Select(e => SafeToLocal(e.PlayedAtUtc).Date)
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            if (days.Count == 0) return 0;

            int longest = 1;
            int current = 1;
            for (int i = 1; i < days.Count; i++)
            {
                if ((days[i] - days[i - 1]).Days == 1)
                {
                    current++;
                    if (current > longest) longest = current;
                }
                else
                {
                    current = 1;
                }
            }
            return longest;
        }
    }
}
