using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Needle.ViewModels;

namespace Needle.Models
{
    public class AlbumGroup : ObservableObject
    {
        private BitmapImage? _coverImage;

        public string Album { get; set; } = "Unknown Album";
        public string Artist { get; set; } = "Unknown Artist";
        public string? ArtworkPath { get; set; }
        public BitmapImage? CoverImage
        {
            get => _coverImage;
            set => SetProperty(ref _coverImage, value);
        }
        public List<Track> Tracks { get; set; } = new List<Track>();
        public int TrackCount => Tracks.Count;
        public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";
        public string TotalDurationText => DurationFormat.FormatLongDuration(Tracks.Sum(t => t.DurationSeconds));
        public DateTime LatestAddedUtc => Tracks.Count == 0 ? DateTime.MinValue : Tracks.Max(t => t.DateAddedUtc);
    }

    /// <summary>"3 min", "48 min", "1 hr 12 min" for a list's running time.</summary>
    public static class DurationFormat
    {
        public static string FormatLongDuration(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds <= 0)
                return "0 min";

            var total = TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds - 1));
            if (total.TotalHours >= 1)
                return total.Minutes > 0 ? $"{(int)total.TotalHours} hr {total.Minutes} min" : $"{(int)total.TotalHours} hr";
            return $"{Math.Max(1, (int)total.TotalMinutes)} min";
        }
    }

    public class ArtistGroup : ObservableObject
    {
        private ImageSource? _image;

        public string Artist { get; set; } = "Unknown Artist";
        public List<Track> Tracks { get; set; } = new List<Track>();
        public int TrackCount => Tracks.Count;
        public int AlbumCount { get; set; }
        public ImageSource? Image
        {
            get => _image;
            set
            {
                if (SetProperty(ref _image, value))
                    OnPropertyChanged(nameof(HasImage));
            }
        }
        public bool HasImage => Image != null;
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
