using System;

namespace Needle.Models
{
    public class PlayHistoryEntry
    {
        public long Id { get; set; }
        public string TrackPath { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public double DurationSeconds { get; set; }
        public double ListenedSeconds { get; set; }
        public DateTime PlayedAtUtc { get; set; }
    }
}
