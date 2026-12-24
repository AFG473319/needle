using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>Confirms copying the library's effective tags/covers (and optional renames)
    /// onto the original audio files for many tracks at once, with a live pre-flight review.</summary>
    public partial class ApplyToFilesDialog : Window
    {
        public sealed record RenameChoice(string Label, string Pattern);

        public bool WriteTags => WriteTagsBox.IsChecked == true;
        public bool WriteCovers => WriteCoversBox.IsChecked == true;
        public string? RenamePattern
            => RenameBox.SelectedItem is RenameChoice c && c.Pattern != TrackFileEditorService.RenameKeep ? c.Pattern : null;

        private readonly IReadOnlyList<Track>? _samples;
        private readonly IReadOnlyList<BulkWriteItemInfo>? _items;
        private readonly int _count;

        public ApplyToFilesDialog(int count, bool wholeLibrary, IReadOnlyList<Track>? sampleTracks = null,
            IReadOnlyList<BulkWriteItemInfo>? items = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _count = count;
            _samples = sampleTracks;
            _items = items;
            RenameLabel.Text = count == 1 ? "FILE NAME (OPTIONAL)" : "FILE NAMES (OPTIONAL)";
            CountText.Text = wholeLibrary
                ? $"All {count} song{(count == 1 ? "" : "s")} in your library"
                : $"{count} selected song{(count == 1 ? "" : "s")}";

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

        private static string Shorten(string value, int max)
        {
            var text = (value ?? string.Empty).Trim();
            return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
        }

        private static bool RenameChanges(BulkWriteItemInfo item, string pattern)
        {
            var stem = TrackFileEditorService.BuildFileStem(pattern, item.Title, item.Artist, item.TrackNumber);
            return !string.Equals(stem, Path.GetFileNameWithoutExtension(item.FilePath), StringComparison.Ordinal);
        }

        private static string NewNameFor(BulkWriteItemInfo item, string pattern)
            => TrackFileEditorService.BuildFileStem(pattern, item.Title, item.Artist, item.TrackNumber)
               + Path.GetExtension(item.FilePath);

        private void Option_Changed(object sender, RoutedEventArgs e) => UpdatePreview();

        private void RenameBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

        private void UpdatePreview()
        {
            if (PreviewText == null || ApplyButton == null) return;
            var writeTags = WriteTags;
            var writeCovers = WriteCovers;
            var pattern = RenamePattern;

            if (_items == null || _items.Count == 0)
            {
                PreviewText.Text = BuildSamplePreview(writeTags, writeCovers);
                UpdateRenamePreview();
                ApplyButton.IsEnabled = writeTags || writeCovers || pattern != null;
                ApplyButton.Content = $"Write to {_count} file{(_count == 1 ? "" : "s")}";
                SafetyText.Text = ApplyButton.IsEnabled
                    ? "Existing files are never overwritten or deleted."
                    : "Choose tags, cover art, or a file name pattern to write.";
                SkipNoteText.Text = "Already-matching files are left untouched. Playing or locked files stay unchanged on disk and are listed in the summary.";
                return;
            }

            var willChange = 0;
            var alreadyMatch = 0;
            var skipped = 0;
            var readOnlyBlocked = 0;
            var samples = new List<string>();
            var renameSamples = new List<string>();

            foreach (var item in _items)
            {
                if (item.Skipped)
                {
                    skipped++;
                    continue;
                }
                var rename = pattern != null && RenameChanges(item, pattern);
                if (rename && renameSamples.Count < 2)
                    renameSamples.Add($"{Path.GetFileName(item.FilePath)}  →  {NewNameFor(item, pattern!)}");

                var changed = (writeTags && item.TagDiffers) || (writeCovers && item.CoverDiffers) || rename;
                if (!changed)
                {
                    alreadyMatch++;
                    continue;
                }
                if (item.ReadOnly)
                {
                    readOnlyBlocked++;
                    continue;
                }
                willChange++;
                if (samples.Count < 3)
                {
                    var parts = new List<string>();
                    if (writeTags && item.TagDiffers && !string.IsNullOrWhiteSpace(item.TagChangeSummary))
                        parts.Add(item.TagChangeSummary!);
                    if (writeCovers && item.CoverDiffers)
                        parts.Add("cover art");
                    if (rename)
                        parts.Add("new file name");
                    samples.Add($"“{Shorten(item.Title, 36)}” — {string.Join(" · ", parts)}");
                }
            }

            if (!writeTags && !writeCovers && pattern == null)
            {
                PreviewText.Text = "Choose tags, cover art, or a file name pattern to write.";
                ApplyButton.IsEnabled = false;
                ApplyButton.Content = "Write to files";
                SafetyText.Text = "Select at least one thing to write above.";
            }
            else if (willChange == 0)
            {
                PreviewText.Text = readOnlyBlocked > 0
                    ? $"No writable files would change. {readOnlyBlocked} read-only file(s) need their Windows read-only flag removed first."
                    : "Every writable file already matches the selected options — nothing to change.";
                ApplyButton.IsEnabled = false;
                ApplyButton.Content = "Write to files";
                SafetyText.Text = "No files need to be rewritten.";
            }
            else
            {
                PreviewText.Text = $"{willChange} file{(willChange == 1 ? "" : "s")} will be updated:"
                                   + samples.Select(s => "\n  " + s).Aggregate(string.Empty, (a, b) => a + b)
                                   + (willChange > samples.Count ? $"\n  …and {willChange - samples.Count} more." : string.Empty);
                ApplyButton.IsEnabled = true;
                ApplyButton.Content = $"Write {willChange} file{(willChange == 1 ? "" : "s")}";
                SafetyText.Text = "Existing files are never overwritten or deleted.";
            }

            var skipParts = new List<string>();
            if (skipped > 0) skipParts.Add($"{skipped} playing or missing file(s) stay unchanged on disk.");
            if (alreadyMatch > 0) skipParts.Add($"{alreadyMatch} already match and won't be touched.");
            if (readOnlyBlocked > 0) skipParts.Add($"{readOnlyBlocked} read-only file(s) need their read-only flag removed first.");
            SkipNoteText.Text = skipParts.Count > 0
                ? string.Join(" ", skipParts)
                : "Already-matching files are left untouched.";

            UpdateRenamePreview(renameSamples);
        }

        private void UpdateRenamePreview(List<string>? prebuiltExamples = null)
        {
            if (RenamePreviewText == null) return;
            var pattern = RenamePattern;
            if (pattern == null)
            {
                RenamePreviewText.Visibility = Visibility.Collapsed;
                RenamePreviewText.Text = string.Empty;
                return;
            }

            RenamePreviewText.Visibility = Visibility.Visible;
            if (prebuiltExamples == null || prebuiltExamples.Count == 0)
            {
                var examples = new List<string>();
                if (_samples is { Count: > 0 })
                {
                    foreach (var t in _samples.Take(2))
                    {
                        var title = string.IsNullOrWhiteSpace(t.Title) ? "Track" : t.Title;
                        var artist = string.IsNullOrWhiteSpace(t.Artist) ? "Artist" : t.Artist;
                        examples.Add($"{Path.GetFileName(t.FilePath)}  →  "
                            + TrackFileEditorService.BuildFileStem(pattern, title, artist, t.TrackNumber) + Path.GetExtension(t.FilePath));
                    }
                }
                prebuiltExamples = examples;
            }
            var suffix = _count > 1
                ? "\nDuplicate names get a \" (2)\" suffix — no file is overwritten."
                : "\nIf that name already exists, a \" (2)\" suffix is used.";
            RenamePreviewText.Text = (prebuiltExamples.Count > 0
                ? string.Join("\n", prebuiltExamples)
                : "Files are renamed to the chosen pattern without overwriting existing files.") + suffix;
        }

        private string BuildSamplePreview(bool writeTags, bool writeCovers)
        {
            var first = _samples is { Count: > 0 } ? _samples[0] : null;
            if (first == null)
                return "The tags and cover art shown in Needle.";
            var cover = string.IsNullOrEmpty(first.ArtworkPath) ? "no cover" : "with cover";
            var parts = new List<string>();
            if (writeTags) parts.Add($"“{first.Title}” — {first.Artist} · {first.Album}");
            if (writeCovers) parts.Add(cover);
            var example = parts.Count > 0 ? "For example: " + string.Join(" · ", parts) : "No field selected to write.";
            return _count > 1 ? example + $" — and {_count - 1} more song{(_count - 1 == 1 ? "" : "s")}." : example + ".";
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
