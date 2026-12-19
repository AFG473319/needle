using System.Windows.Media.Imaging;

namespace Needle.Models
{
    /// <summary>
    /// A card on the home page: a recently played track or a recently added album.
    /// </summary>
    public sealed class ShelfItem
    {
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public BitmapImage? Artwork { get; init; }
        public Track? Track { get; init; }
        public AlbumGroup? Album { get; init; }
    }
}
