using System;
using System.Collections.Generic;
using Needle.ViewModels;

namespace Needle.Models
{
    public class Playlist : ObservableObject
    {
        private string _name = string.Empty;
        private int _trackCount;

        public long Id { get; set; }

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public DateTime CreatedUtc { get; set; }

        public int TrackCount
        {
            get => _trackCount;
            set
            {
                if (SetProperty(ref _trackCount, value))
                {
                    OnPropertyChanged(nameof(TrackCountText));
                }
            }
        }

        public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";

        public List<Track> Tracks { get; set; } = new List<Track>();
    }
}
