namespace Needle.Models
{
    public enum RepeatMode
    {
        Off = 0,
        All = 1,
        One = 2
    }

    public enum SortField
    {
        Title = 0,
        Artist = 1,
        Album = 2,
        Duration = 3,
        DateAdded = 4,
        PlayCount = 5,
        TrackOrder = 6
    }

    public enum NavPage
    {
        AllTracks = 0,
        Albums = 1,
        Artists = 2,
        Folders = 3,
        Favorites = 4,
        Playlists = 5,
        Queue = 6,
        Wrapped = 7,
        Settings = 8,
        NowPlaying = 9,
        Home = 10,
        Download = 11
    }

    public enum SleepTimerOption
    {
        Off = 0,
        Minutes15 = 15,
        Minutes30 = 30,
        Minutes45 = 45,
        Minutes60 = 60,
        EndOfTrack = -1
    }

    public enum WrappedRangeType
    {
        Month = 0,
        Year = 1
    }

    /// <summary>Where the Download page searches for music through yt-dlp.</summary>
    public enum DownloadSource
    {
        YouTube = 0,
        SoundCloud = 1
    }

    /// <summary>How per-track loudness measurements turn into a playback gain.</summary>
    public enum LoudnessMode
    {
        /// <summary>Match the average (gated RMS) loudness of every song.</summary>
        Average = 0,
        /// <summary>Match the loudest peak of every song.</summary>
        Peak = 1
    }
}
