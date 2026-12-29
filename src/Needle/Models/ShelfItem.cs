using System.Windows.Media.Imaging;
using Needle.ViewModels;

namespace Needle.Models
{
    /// <summary>
    /// A card on the home page: either one song or one album, never both.
    /// </summary>
    public sealed class ShelfItem : ObservableObject
    {
        private BitmapImage? _artwork;

        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public BitmapImage? Artwork
        {
            get => _artwork;
            set => SetProperty(ref _artwork, value);
        }
        public Track? Track { get; init; }
        public AlbumGroup? Album { get; init; }
    }
}
