using System.Collections.Generic;

namespace Needle.Models
{
    public class AppSettings
    {
        public string? MusicFolder { get; set; }
        public double Volume { get; set; } = 0.75;
        public bool IsMuted { get; set; }
        public bool IsShuffle { get; set; }
        public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
        public bool MinimizeToTray { get; set; } = false;
        public bool CloseToTray { get; set; } = true;
        public bool WatchFolderChanges { get; set; } = true;
        public SortField SortField { get; set; } = SortField.Title;
        public bool SortAscending { get; set; } = true;
        public bool CleanMetadata { get; set; } = true;
        public bool NormalizeVolume { get; set; }
        public LoudnessMode NormalizeMode { get; set; } = LoudnessMode.Average;
        public string? DownloadFolder { get; set; }
        public string WatermarkBlocklist { get; set; } = string.Empty;
        public string ProxyAddress { get; set; } = string.Empty;
        public bool YtDlpCookiesEnabled { get; set; }
        public AppTheme Theme { get; set; } = AppTheme.Classic;
        public bool IsLightMode { get; set; }
        public double? WindowLeft { get; set; }
        public double? WindowTop { get; set; }
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public bool WindowIsMaximized { get; set; }
    }

    public class QueueState
    {
        public List<string> TrackPaths { get; set; } = new List<string>();
        public int CurrentIndex { get; set; } = -1;
        public double PositionSeconds { get; set; }
        public HashSet<int> ManualIndices { get; set; } = new HashSet<int>();
    }
}
