using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Needle.Models;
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

        private readonly IReadOnlyList<Track>? _samples;

        public ApplyToFilesDialog(int count, bool wholeLibrary, IReadOnlyList<Track>? sampleTracks = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _samples = sampleTracks;
            RenameLabel.Text = count == 1 ? "FILE NAME (OPTIONAL)" : "FILE NAMES (OPTIONAL)";
            CountText.Text = wholeLibrary
                ? $"All {count} song{(count == 1 ? "" : "s")} in your library"
                : $"{count} selected song{(count == 1 ? "" : "s")}";
            ApplyButton.Content = $"Write to {count} file{(count == 1 ? "" : "s")}";
            PreviewText.Text = BuildPreview(count);

            RenameBox.ItemsSource = new List<RenameChoice>
            {
                new(count == 1 ? "Keep current file name" : "Keep current file names", TrackFileEditorService.RenameKeep),
                new("Artist - Title", TrackFileEditorService.RenameArtistTitle),
                new("Title", TrackFileEditorService.RenameTitleOnly),
                new("Track number - Title", TrackFileEditorService.RenameTrackTitle)
            };
            RenameBox.SelectedIndex = 0;
            UpdatePreview();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        private string BuildPreview(int count)
        {
            var first = _samples is { Count: > 0 } ? _samples[0] : null;
            if (first == null)
                return "The tags and cover art shown in Needle for these songs.";
            var cover = string.IsNullOrEmpty(first.ArtworkPath) ? "no cover" : "with cover";
            var example = $"For example: “{first.Title}” — {first.Artist} · {first.Album} ({cover})";
            return count > 1 ? example + $" — and {count - 1} more song{(count - 1 == 1 ? "" : "s")}." : example + ".";
        }

        private void RenameBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdatePreview();

        private void UpdatePreview()
        {
            if (RenamePreviewText == null) return;
            var pattern = RenamePattern;
            if (pattern == null)
            {
                RenamePreviewText.Text = "Every file keeps its current name on disk.";
                return;
            }
            if (_samples is not { Count: > 0 })
            {
                RenamePreviewText.Text = "Files are renamed to the chosen pattern; duplicate names get a \" (2)\" suffix — no file is overwritten.";
                return;
            }
            var examples = _samples.Take(2).Select(t =>
            {
                var title = string.IsNullOrWhiteSpace(t.Title) ? "Track" : t.Title;
                var artist = string.IsNullOrWhiteSpace(t.Artist) ? "Artist" : t.Artist;
                var ext = System.IO.Path.GetExtension(t.FilePath);
                return TrackFileEditorService.BuildFileStem(pattern, title, artist, t.TrackNumber) + ext;
            }).ToList();
            RenamePreviewText.Text = _samples.Count == 1
                ? $"New file name: {examples[0]}"
                : $"Examples: {string.Join(", ", examples.Select(x => $"\"{x}\""))}. Duplicate names get a \" (2)\" suffix — no file is overwritten.";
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
