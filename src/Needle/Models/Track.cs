using System;
using System.IO;
using System.Windows.Media.Imaging;
using Needle.ViewModels;

namespace Needle.Models
{
    public class Track : ObservableObject
    {
        private bool _isFavorite;
        private int _playCount;
        private bool _isPlaying;
        private BitmapImage? _thumbnail;
        private string _title = string.Empty;
        private string _artist = "Unknown Artist";
        private string _album = string.Empty;

        public long Id { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }
        public string Artist
        {
            get => _artist;
            set => SetProperty(ref _artist, value);
        }
        /// <summary>Optional release name. Empty means the song has no album tag.</summary>
        public string Album
        {
            get => _album;
            set => SetProperty(ref _album, value);
        }
        public string DisplayAlbum => string.IsNullOrWhiteSpace(Album) ? "—" : Album;
        public string FolderPath { get; set; } = string.Empty;
        public int TrackNumber { get; set; }
        public double DurationSeconds { get; set; }
        public long FileSize { get; set; }
        public DateTime LastModifiedUtc { get; set; }
        public DateTime DateAddedUtc { get; set; }
        public string? ArtworkPath { get; set; }
        public string Isrc { get; set; } = string.Empty;
        public string MusicBrainzRecordingId { get; set; } = string.Empty;
        public string MusicBrainzReleaseId { get; set; } = string.Empty;

        /// <summary>Gated RMS loudness measured from the audio (dBFS); null until analyzed.</summary>
        public double? LoudnessRmsDb { get; set; }
        /// <summary>Loudest sample measured from the audio (dBFS); null until analyzed.</summary>
        public double? LoudnessPeakDb { get; set; }

        public bool IsFavorite
        {
            get => _isFavorite;
            set => SetProperty(ref _isFavorite, value);
        }

        public int PlayCount
        {
            get => _playCount;
            set => SetProperty(ref _playCount, value);
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set => SetProperty(ref _isPlaying, value);
        }

        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            set => SetProperty(ref _thumbnail, value);
        }

        public string FileName => Path.GetFileName(FilePath);
        public string FolderName => string.IsNullOrEmpty(FolderPath) ? string.Empty : Path.GetFileName(FolderPath);
        public string Extension => Path.GetExtension(FilePath).ToLowerInvariant();
        public TimeSpan Duration => TimeSpan.FromSeconds(
            double.IsFinite(DurationSeconds) && DurationSeconds > 0
                ? Math.Min(DurationSeconds, TimeSpan.MaxValue.TotalSeconds - 1)
                : 0);

        public string DurationText
        {
            get
            {
                var ts = Duration;
                return ts.TotalHours >= 1
                    ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                    : ts.ToString(@"m\:ss");
            }
        }
    }
}
