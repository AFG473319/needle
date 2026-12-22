using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace Needle.Models
{
    /// <summary>One page of the Wrapped story.</summary>
    public sealed class StoryPage
    {
        public string TemplateKey { get; init; } = "StoryCover";
        public string Slug { get; init; } = "page";
        public string Eyebrow { get; init; } = string.Empty;
        public string Headline { get; init; } = string.Empty;
        public string Subline { get; init; } = string.Empty;
        public ImageSource? Image { get; init; }
        public List<RankedItem> Items { get; init; } = new();
        public List<KeyValuePair<string, string>> Stats { get; init; } = new();

        private static string Minutes(double seconds)
        {
            var minutes = (int)Math.Clamp(double.IsFinite(seconds) ? seconds / 60 : 0, 0, int.MaxValue);
            if (minutes < 60) return $"{minutes} minute" + (minutes == 1 ? "" : "s");
            var hours = minutes / 60;
            var rem = minutes % 60;
            return rem > 0 ? $"{hours} hour" + (hours == 1 ? "" : "s") + $" {rem} minutes" : $"{hours} hour" + (hours == 1 ? "" : "s");
        }

        public static List<StoryPage> FromReport(WrappedReport report)
        {
            var pages = new List<StoryPage>();
            if (!report.HasData) return pages;

            var period = report.PeriodLabel;
            var tracks = report.TopTracks.Count > 0 ? report.TopTracks[0] : null;
            var artist = report.TopArtists.Count > 0 ? report.TopArtists[0] : null;
            var album = report.TopAlbums.Count > 0 ? report.TopAlbums[0] : null;

            pages.Add(new StoryPage
            {
                Slug = "intro",
                Eyebrow = "NEEDLE WRAPPED  ·  " + period.ToUpperInvariant(),
                Headline = $"You listened to {report.TotalTimeFormatted} of music.",
                Subline = $"{report.TotalPlays} play" + (report.TotalPlays == 1 ? "" : "s") + $", {report.TopTracks.Count + report.TopArtists.Count} favorites, all counted on this computer.",
                Image = album?.Image ?? artist?.Image ?? tracks?.Image
            });

            if (artist != null)
                pages.Add(new StoryPage
                {
                    Slug = "top-artist",
                    TemplateKey = "StoryArtist",
                    Eyebrow = "YOUR TOP ARTIST",
                    Headline = artist.Title,
                    Subline = $"{Minutes(artist.ListenedSeconds)} across {artist.PlayCount} play" + (artist.PlayCount == 1 ? "" : "s") + ".",
                    Image = artist.Image
                });

            if (tracks != null)
                pages.Add(new StoryPage
                {
                    Slug = "top-track",
                    Eyebrow = "ON REPEAT",
                    Headline = tracks.Title,
                    Subline = $"{tracks.Subtitle}  ·  {tracks.PlayCount} play" + (tracks.PlayCount == 1 ? "" : "s"),
                    Image = tracks.Image
                });

            pages.Add(new StoryPage
            {
                Slug = "top-tracks",
                TemplateKey = "StoryList",
                Eyebrow = "YOUR TOP TRACKS",
                Headline = "The five you kept coming back to.",
                Items = report.TopTracks
            });

            pages.Add(new StoryPage
            {
                Slug = "top-artists",
                TemplateKey = "StoryList",
                Eyebrow = "YOUR TOP ARTISTS",
                Headline = "Who soundtracked " + period + ".",
                Items = report.TopArtists
            });

            pages.Add(new StoryPage
            {
                Slug = "top-albums",
                TemplateKey = "StoryList",
                Eyebrow = "YOUR TOP ALBUMS",
                Headline = "Played front to back.",
                Items = report.TopAlbums
            });

            if (album != null)
                pages.Add(new StoryPage
                {
                    Slug = "top-album",
                    Eyebrow = "YOUR TOP ALBUM",
                    Headline = album.Title,
                    Subline = $"{album.Subtitle}  ·  {Minutes(album.ListenedSeconds)}",
                    Image = album.Image
                });

            pages.Add(new StoryPage
            {
                Slug = "numbers",
                TemplateKey = "StoryStats",
                Eyebrow = "THE NUMBERS",
                Headline = "How " + period + " sounded.",
                Stats = new List<KeyValuePair<string, string>>
                {
                    new("Total plays", report.TotalPlays.ToString()),
                    new("Longest streak", report.StreakLabel),
                    new("Favorite day", report.TopDayLabel),
                    new("Peak hour", report.TopHourLabel)
                }
            });

            pages.Add(new StoryPage
            {
                Slug = "outro",
                Eyebrow = "SEE YOU NEXT " + (report.RangeType == WrappedRangeType.Year ? "YEAR" : "MONTH"),
                Headline = "Thank you for listening.",
                Subline = "Needle counts nothing beyond this computer. Export these pages to share them if you like.",
                Image = artist?.Image ?? album?.Image
            });

            return pages;
        }
    }
}
