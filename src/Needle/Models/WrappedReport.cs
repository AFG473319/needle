using System.Collections.Generic;

namespace Needle.Models
{
    public class RankedItem
    {
        public int Rank { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public int PlayCount { get; set; }
        public double ListenedSeconds { get; set; }
        public double BarFraction { get; set; }
        public System.Windows.Media.ImageSource? Image { get; set; }

        public string PlayCountText => PlayCount == 1 ? "1 play" : $"{PlayCount} plays";

        public string DurationText
        {
            get
            {
                var minutes = (int)(ListenedSeconds / 60);
                if (minutes < 60)
                    return $"{minutes}m";
                var hours = minutes / 60;
                var remMin = minutes % 60;
                return remMin > 0 ? $"{hours}h {remMin}m" : $"{hours}h";
            }
        }
    }

    public class WrappedReport
    {
        public string PeriodLabel { get; set; } = string.Empty;
        public WrappedRangeType RangeType { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public double TotalListenedSeconds { get; set; }
        public int TotalPlays { get; set; }
        public int LongestStreakDays { get; set; }
        public string TopHourLabel { get; set; } = "—";
        public string TopDayLabel { get; set; } = "—";
        public List<RankedItem> TopTracks { get; set; } = new List<RankedItem>();
        public List<RankedItem> TopArtists { get; set; } = new List<RankedItem>();
        public List<RankedItem> TopAlbums { get; set; } = new List<RankedItem>();

        public bool HasData => TotalPlays > 0;

        public string TotalTimeFormatted
        {
            get
            {
                var totalMinutes = (int)(TotalListenedSeconds / 60);
                if (totalMinutes < 60)
                    return $"{totalMinutes} min";
                var hours = totalMinutes / 60;
                var rem = totalMinutes % 60;
                return rem > 0 ? $"{hours}h {rem}m" : $"{hours}h";
            }
        }

        public string StreakLabel => LongestStreakDays == 1 ? "1 day" : $"{LongestStreakDays} days";
    }
}
