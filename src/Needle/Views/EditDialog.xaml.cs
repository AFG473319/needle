using System;
using System.Windows;
using System.Windows.Input;

namespace Needle.Views
{
    public partial class EditDialog : Window
    {
        /// <summary>What the user chose. Null fields mean "leave this value as it is".</summary>
        public sealed record Outcome(string? Title, string? Artist, string? Album, bool WriteToFiles, bool Reset);

        public Outcome? Choice { get; private set; }
        public string SongTitle => TitleBox.Text.Trim();
        public string Artist => ArtistBox.Text.Trim();
        public string Album => AlbumBox.Text.Trim();

        private readonly string? _title;
        private readonly string _artist;
        private readonly string _album;

        /// <summary>Raised by "Look up online"; the lookup window runs while this one waits underneath.</summary>
        public event Action? OnlineRequested;

        public EditDialog(string heading, string? title, string artist, string album)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _title = title;
            _artist = artist;
            _album = album;

            Heading.Text = heading;
            Note.Text = title == null
                ? "Artist and album are set for every selected track. Titles stay as they are."
                : "Changes are kept in the library and survive rescans.";
            var pair = Needle.Services.MetadataCleanerService.CleanArtistAndTitle(title ?? string.Empty, artist);
            TitleBox.Text = title != null ? pair.Title : string.Empty;
            TitleBox.IsEnabled = title != null;
            ArtistBox.Text = pair.Artist.Length > 0 ? pair.Artist : artist;
            AlbumBox.Text = album;

            Loaded += (_, _) =>
            {
                (TitleBox.IsEnabled ? TitleBox : ArtistBox).Focus();
                (TitleBox.IsEnabled ? TitleBox : ArtistBox).SelectAll();
            };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        // Marks the three boxes with what the lookup confirmed, so the user still presses Save.
        public void ApplyLookup(string artist, string album, string? title)
        {
            ArtistBox.Text = artist;
            AlbumBox.Text = album;
            if (title != null && TitleBox.IsEnabled) TitleBox.Text = title;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            Choice = new Outcome(
                TitleBox.IsEnabled && TitleBox.Text.Trim() != _title ? TitleBox.Text.Trim() : null,
                ArtistBox.Text.Trim() != _artist ? ArtistBox.Text.Trim() : null,
                AlbumBox.Text.Trim() != _album ? AlbumBox.Text.Trim() : null,
                WriteBox.IsChecked == true,
                Reset: false);
            DialogResult = true;
            Close();
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            Choice = new Outcome(null, null, null, false, Reset: true);
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Online_Click(object sender, RoutedEventArgs e) => OnlineRequested?.Invoke();
    }
}
