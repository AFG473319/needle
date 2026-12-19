using System;
using Needle.ViewModels;

namespace Needle.Models
{
    public class LyricLine : ObservableObject
    {
        private bool _isActive;

        public TimeSpan Timestamp { get; set; }
        public string Text { get; set; } = string.Empty;

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        public string TimestampText => Timestamp.ToString(@"m\:ss");
    }
}
