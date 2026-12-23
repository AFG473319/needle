using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>Confirms copying the library's effective tags/covers (and optional renames)
    /// onto the original audio files for many tracks at once.</summary>
    public partial class ApplyToFilesDialog : Window
    {
        public sealed record RenameChoice(string Label, string Pattern);

        public bool WriteTags => WriteTagsBox.IsChecked == true;
        public bool WriteCovers => WriteCoversBox.IsChecked == true;
        public string? RenamePattern
            => RenameBox.SelectedItem is RenameChoice c && c.Pattern != TrackFileEditorService.RenameKeep ? c.Pattern : null;

        public ApplyToFilesDialog(int count, bool wholeLibrary)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            CountText.Text = wholeLibrary
                ? $"All {count} songs in your library will be updated."
                : $"{count} selected song{(count == 1 ? "" : "s")} will be updated.";
            ApplyButton.Content = $"Apply to {count} file{(count == 1 ? "" : "s")}";

            RenameBox.ItemsSource = new List<RenameChoice>
            {
                new("Keep current file names", TrackFileEditorService.RenameKeep),
                new("Artist - Title", TrackFileEditorService.RenameArtistTitle),
                new("Title", TrackFileEditorService.RenameTitleOnly),
                new("Track number - Title", TrackFileEditorService.RenameTrackTitle)
            };
            RenameBox.SelectedIndex = 0;
            UpdatePreview();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        private void RenameBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdatePreview();

        private void UpdatePreview()
        {
            if (RenamePreviewText == null) return;
            RenamePreviewText.Text = RenamePattern == null
                ? "Each file keeps its current name on disk."
                : "Files are renamed to the chosen pattern; names that already exist get a number suffix.";
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
