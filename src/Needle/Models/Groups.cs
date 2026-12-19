using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace Needle.Models
{
    public class AlbumGroup
    {
        public string Album { get; set; } = "Unknown Album";
        public string Artist { get; set; } = "Unknown Artist";
        public string? ArtworkPath { get; set; }
        public BitmapImage? CoverImage { get; set; }
        public List<Track> Tracks { get; set; } = new List<Track>();
        public int TrackCount => Tracks.Count;
        public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";
    }

    public class ArtistGroup
    {
        public string Artist { get; set; } = "Unknown Artist";
        public List<Track> Tracks { get; set; } = new List<Track>();
        public int TrackCount => Tracks.Count;
        public int AlbumCount { get; set; }
        public string SummaryText =>
            $"{AlbumCount} {(AlbumCount == 1 ? "album" : "albums")} · {TrackCount} {(TrackCount == 1 ? "track" : "tracks")}";
    }

    public class FolderGroup
    {
        public string FolderPath { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public List<Track> Tracks { get; set; } = new List<Track>();
        public int TrackCount => Tracks.Count;
        public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";
    }
}
