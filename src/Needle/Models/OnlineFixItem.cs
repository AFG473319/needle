using System.Collections.Generic;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Models
{
    public enum OnlineFixState { Waiting, Found, Possible, NotFound, Failed, Skipped }

    /// <summary>One song of the online pass: every copy of it, what MusicBrainz offered, and whether the user keeps it.</summary>
    public sealed class OnlineFixItem : ObservableObject
    {
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public bool HasAlbum { get; init; }
        public string Album { get; set; } = string.Empty;
        public double DurationSeconds { get; set; }
        public int TrackNumber { get; set; }
        public string Isrc { get; set; } = string.Empty;
        public string RecordingId { get; set; } = string.Empty;
        public string ReleaseId { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;

        public OnlineSongLookup Lookup() => new()
        {
            Title = Title,
            Artist = Artist,
            Album = Album,
            DurationSeconds = DurationSeconds,
            TrackNumber = TrackNumber,
            Isrc = Isrc,
            RecordingId = RecordingId,
            ReleaseId = ReleaseId
        };
        public List<Track> Tracks { get; } = new();
        public OnlineRelease? Release { get; private set; }
        public OnlineFixState State { get; private set; } = OnlineFixState.Waiting;

        private bool _checked;
        /// <summary>Matches start ticked and the rest clear; the user decides what is kept.</summary>
        public bool Checked
        {
            get => _checked;
            set => SetProperty(ref _checked, value);
        }

        public bool CanTick => Release != null;
        public string AlbumLine => State switch
        {
            OnlineFixState.Found or OnlineFixState.Possible => Release?.Title ?? string.Empty,
            OnlineFixState.NotFound => "No match found",
            OnlineFixState.Failed => "Could not be checked",
            _ => "Not checked"
        };
        public string AlbumDetail => Release == null ? string.Empty
            : (HasAlbum ? "Current: " + Album + "  →  " : string.Empty)
              + (State == OnlineFixState.Possible ? "Possible match  ·  " : string.Empty)
              + Release.Artist + "  ·  " + Release.Detail
              + (Release.Source == "MusicBrainz" ? string.Empty : "  ·  " + Release.Source);

        public void SetResult(OnlineRelease? release, OnlineFixState state)
        {
            Release = release;
            State = state;
            // Only songs missing an album are ticked automatically; replacing an existing
            // album name requires the user to tick that row explicitly in the review.
            _checked = state == OnlineFixState.Found && !HasAlbum;
            foreach (var name in new[] { nameof(Release), nameof(State), nameof(Checked), nameof(CanTick), nameof(AlbumLine), nameof(AlbumDetail) })
                OnPropertyChanged(name);
        }
    }
}
