using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.Views
{
    public partial class EditDialog : Window
    {
        /// <summary>What the user chose. Null text/track values mean "leave that tag unchanged".</summary>
        public sealed record Outcome(
            string? Title,
            string? Artist,
            string? Album,
            int? TrackNumber,
            string? CoverImagePath,
            bool RemoveCover,
            bool WriteToFiles,
            bool Reset,
            string? RenamePattern,
            string? CustomFileName,
            bool CoverChanged = false);

        public sealed record RenameChoice(string Label, string Pattern);

        public Outcome? Choice { get; private set; }
        public string SongTitle => TitleBox.Text.Trim();
        public string Artist => ArtistBox.Text.Trim();
        public string Album => AlbumBox.Text.Trim();
        public string? PendingCoverPath => _coverPath;

        private readonly bool _single;
        private readonly string? _title;
        private readonly string _artist;
        private readonly string _album;
        private readonly string _initialTrackText;
        private readonly string _currentFileStem;
        private readonly string _extension;
        private readonly IReadOnlyList<Track>? _tracks;
        private string? _coverPath;
        private bool _removeCover;
        private bool _coverModified;
        private bool _updatingName;

        public event Action? OnlineRequested;

        /// <summary>When <paramref name="title"/> is null the dialog is in batch mode: blank fields
        /// keep each track's own value and typing a value applies it to every selected track.</summary>
        public EditDialog(
            string heading,
            string? title,
            string artist,
            string album,
            int trackNumber = 0,
            string? coverPath = null,
            IReadOnlyList<Track>? tracks = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _title = title;
            _artist = artist ?? string.Empty;
            _album = album ?? string.Empty;
            _single = title != null;
            _tracks = tracks;

            Heading.Text = heading;

            var pair = MetadataCleanerService.CleanArtistAndTitle(title ?? string.Empty, artist ?? string.Empty);
            TitleBox.Text = title != null ? pair.Title : string.Empty;
            ArtistBox.Text = _single
                ? (pair.Artist.Length > 0 ? pair.Artist : _artist)
                : artist ?? string.Empty;
            AlbumBox.Text = _album;

            // Batch mode edits only fields that make sense for many songs; titles and track numbers stay put.
            SingleOnlyRow.Visibility = _single ? Visibility.Visible : Visibility.Collapsed;
            BatchHintText.Visibility = _single ? Visibility.Collapsed : Visibility.Visible;
            ArtistWatermark.Text = _single ? "Artist" : "Leave blank to keep each song's artist";
            AlbumWatermark.Text = _single ? "Album" : "Leave blank to keep each song's album";

            _initialTrackText = _single && trackNumber > 0 ? trackNumber.ToString(CultureInfo.InvariantCulture) : string.Empty;
            TrackBox.Text = _initialTrackText;

            var currentPath = tracks is { Count: > 0 } ? tracks[0].FilePath : string.Empty;
            _extension = !string.IsNullOrEmpty(currentPath) ? Path.GetExtension(currentPath) : ".mp3";
            _currentFileStem = !string.IsNullOrEmpty(currentPath)
                ? Path.GetFileNameWithoutExtension(currentPath)
                : (title != null ? pair.Title : "Track");

            RenameLabel.Text = _single ? "FILE NAME (OPTIONAL)" : "FILE NAMES (OPTIONAL)";
            NewFileNameLabel.Text = $"NEW FILE NAME (WITHOUT {_extension.ToUpperInvariant()})";
            RenamePatternBox.ItemsSource = new List<RenameChoice>
            {
                new(_single ? "Keep current file name" : "Keep current file names", TrackFileEditorService.RenameKeep),
                new("Artist - Title", TrackFileEditorService.RenameArtistTitle),
                new("Title", TrackFileEditorService.RenameTitleOnly),
                new("Track number - Title", TrackFileEditorService.RenameTrackTitle)
            };
            RenamePatternBox.SelectedIndex = 0;

            _coverPath = coverPath;
            ShowCoverPreview(coverPath);
            CoverHintText.Text = !string.IsNullOrEmpty(coverPath)
                ? "Current cover"
                : (_single ? "No cover" : "No shared cover");
            RemoveCoverButton.IsEnabled = !string.IsNullOrEmpty(coverPath);

            UpdateDestinationState();

            Loaded += (_, _) =>
            {
                if (_single)
                {
                    TitleBox.Focus();
                    TitleBox.SelectAll();
                }
                else
                {
                    ArtistBox.Focus();
                }
            };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        public void ApplyLookup(string artist, string album, string? title, int? trackNumber = null)
        {
            ArtistBox.Text = artist;
            AlbumBox.Text = album;
            if (title != null && _single)
                TitleBox.Text = title;
            if (trackNumber is > 0 && _single)
                TrackBox.Text = trackNumber.Value.ToString(CultureInfo.InvariantCulture);
            RefreshStemFromPattern();
        }

        /// <summary>Sets a freshly fetched cover (from online lookup) to apply on Save.</summary>
        public void ApplyCover(string? coverPath)
        {
            if (string.IsNullOrEmpty(coverPath) || !File.Exists(coverPath))
                return;
            _coverPath = coverPath;
            _removeCover = false;
            _coverModified = true;
            ShowCoverPreview(coverPath);
            CoverHintText.Text = "New cover ready";
            CoverHintText.Foreground = (Brush)FindResource("Accent");
            RemoveCoverButton.IsEnabled = true;
        }

        private void ChooseCover_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose cover art",
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|All files|*.*"
            };
            if (dialog.ShowDialog(this) != true)
                return;

            var jpeg = TrackFileEditorService.PrepareCoverJpeg(dialog.FileName);
            if (jpeg == null)
            {
                CoverHintText.Text = "That image couldn't be read — pick a JPG or PNG.";
                CoverHintText.Foreground = (Brush)FindResource("Accent");
                return;
            }

            _coverPath = dialog.FileName;
            _removeCover = false;
            _coverModified = true;
            ShowCoverPreview(dialog.FileName);
            CoverHintText.Text = "New cover ready";
            CoverHintText.Foreground = (Brush)FindResource("Accent");
            RemoveCoverButton.IsEnabled = true;
        }

        private void RemoveCover_Click(object sender, RoutedEventArgs e)
        {
            _coverPath = null;
            _removeCover = true;
            _coverModified = true;
            ShowCoverPreview(null);
            CoverHintText.Text = "Cover will be removed on Save";
            CoverHintText.Foreground = (Brush)FindResource("Accent");
            RemoveCoverButton.IsEnabled = false;
        }

        private void ShowCoverPreview(string? path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    CoverImage.Source = null;
                    CoverPlaceholder.Visibility = Visibility.Visible;
                    return;
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 256;
                image.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                CoverImage.Source = image;
                CoverPlaceholder.Visibility = Visibility.Collapsed;
            }
            catch
            {
                CoverImage.Source = null;
                CoverPlaceholder.Visibility = Visibility.Visible;
            }
        }

        private string SelectedRenamePattern()
            => RenamePatternBox?.SelectedItem is RenameChoice choice ? choice.Pattern : TrackFileEditorService.RenameKeep;

        private int PreviewTrackNumber()
        {
            if (int.TryParse(TrackBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0)
                return n;
            return _tracks is { Count: > 0 } ? _tracks[0].TrackNumber : 0;
        }

        private void RenamePatternBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (RenamePatternBox.ItemsSource == null)
                return;
            RefreshStemFromPattern();
        }

        private void RefreshStemFromPattern()
        {
            if (FileNameBox == null || RenamePreviewText == null || NewFileNameLabel == null)
                return;
            var pattern = SelectedRenamePattern();
            _updatingName = true;
            try
            {
                if (pattern == TrackFileEditorService.RenameKeep)
                {
                    NewFileNameLabel.Visibility = Visibility.Collapsed;
                    FileNameBox.Visibility = Visibility.Collapsed;
                    FileNameBox.Text = _currentFileStem;
                }
                else if (_single)
                {
                    NewFileNameLabel.Visibility = Visibility.Visible;
                    FileNameBox.Visibility = Visibility.Visible;
                    FileNameBox.IsReadOnly = false;
                    var title = string.IsNullOrWhiteSpace(TitleBox.Text) ? _currentFileStem : TitleBox.Text.Trim();
                    FileNameBox.Text = TrackFileEditorService.BuildFileStem(pattern, title, ArtistBox.Text.Trim(), PreviewTrackNumber());
                }
                else
                {
                    // Batch renames build each stem from its own track, never from one shared text box.
                    NewFileNameLabel.Visibility = Visibility.Collapsed;
                    FileNameBox.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                _updatingName = false;
            }
            UpdateRenamePreview();
        }

        private void TagField_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (RenamePatternBox == null || FileNameBox == null)
                return;
            if (SelectedRenamePattern() != TrackFileEditorService.RenameKeep)
                RefreshStemFromPattern();
        }

        private void FileNameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (!_updatingName)
                UpdateRenamePreview();
        }

        private void UpdateRenamePreview()
        {
            if (RenamePreviewText == null)
                return;
            var pattern = SelectedRenamePattern();
            if (pattern == TrackFileEditorService.RenameKeep)
            {
                RenamePreviewText.Text = _single
                    ? "The file name stays as it is on disk."
                    : "Every file keeps its current name on disk.";
                return;
            }
            if (WriteBox?.IsChecked != true)
            {
                RenamePreviewText.Text = "Renaming needs “Apply changes to the original audio files” turned on.";
                return;
            }
            if (_single)
            {
                var stem = TrackFileEditorService.SanitizeFileStem(FileNameBox.Text);
                RenamePreviewText.Text = $"New file name: {stem}{_extension}";
                return;
            }

            if (_tracks == null || _tracks.Count == 0)
            {
                RenamePreviewText.Text = "Each file is renamed to the chosen pattern; names that already exist get a \" (2)\" suffix.";
                return;
            }
            var examples = _tracks.Take(2).Select(t =>
            {
                var title = string.IsNullOrWhiteSpace(t.Title) ? "Track" : t.Title;
                var artist = string.IsNullOrWhiteSpace(t.Artist) ? "Artist" : t.Artist;
                return TrackFileEditorService.BuildFileStem(pattern, title, artist, t.TrackNumber) + _extension;
            }).ToList();
            RenamePreviewText.Text = _tracks.Count == 1
                ? $"New file name: {examples[0]}"
                : $"Examples: {string.Join(", ", examples.Select(x => $"\"{x}\""))}. Duplicate names get a \" (2)\" suffix — no file is overwritten.";
        }

        private void WriteBox_Changed(object sender, RoutedEventArgs e) => UpdateDestinationState();

        private void SetNote(string text, bool warning = false)
        {
            if (Note == null) return;
            Note.Text = text;
            Note.Foreground = (Brush)FindResource(warning ? "Accent" : "TextSecondary");
        }

        private void UpdateDestinationState()
        {
            if (SaveButton == null || WriteBox == null)
                return;
            var write = WriteBox.IsChecked == true;
            SaveButton.Content = write ? "Save to files" : "Save to library only";
            WriteNoteText.Text = write
                ? "Writes tags, cover art and the new file name into the audio files. Audio data is never altered."
                : "Keeps your files on disk untouched and stores the edits only in Needle's library.";
            SetNote(_single
                ? (write
                    ? "Changes are written into the audio file's tags and cover art. The sound itself is never changed."
                    : "Files on disk stay untouched — changes are shown only inside Needle.")
                : (write
                    ? "Filled-in boxes are written to every selected file; blank boxes keep each song's own value."
                    : "Files on disk stay untouched — changes are shown only inside Needle; blank boxes keep each song's own value."));
            RenameCard.IsEnabled = write;
            RenameCard.Opacity = write ? 1 : 0.45;
            RefreshStemFromPattern();
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var outcome = BuildOutcome();
            if (outcome == null)
                return;
            Choice = outcome;
            DialogResult = true;
            Close();
        }

        /// <summary>Builds the chosen outcome, or returns null (and highlights the box) when
        /// a field fails validation. Separated from closing so tests can call it off-screen.</summary>
        internal Outcome? BuildOutcome()
        {
            int? trackOut = null;
            string? titleOut = null;
            string? artistOut = null;
            string? albumOut = null;
            if (_single)
            {
                // Single-song fields carry their full displayed value so Save to files writes what Needle shows,
                // including values that came from cleaning or an earlier library-only edit.
                var raw = TrackBox.Text.Trim();
                if (raw.Length == 0)
                    trackOut = 0;
                else if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 9999)
                    trackOut = n;
                else
                {
                    SetNote("Track # must be a whole number between 0 and 9999 (or left blank).", warning: true);
                    TrackBox.Focus();
                    TrackBox.SelectAll();
                    return null;
                }
                titleOut = TitleBox.Text.Trim();
                artistOut = ArtistBox.Text.Trim();
                albumOut = AlbumBox.Text.Trim();
            }
            else
            {
                artistOut = string.IsNullOrWhiteSpace(ArtistBox.Text) ? null : ArtistBox.Text.Trim();
                albumOut = string.IsNullOrWhiteSpace(AlbumBox.Text) ? null : AlbumBox.Text.Trim();
            }

            var pattern = SelectedRenamePattern();
            string? renamePattern = WriteBox.IsChecked == true && pattern != TrackFileEditorService.RenameKeep ? pattern : null;
            string? customName = renamePattern != null && _single ? FileNameBox.Text.Trim() : null;

            return new Outcome(
                titleOut,
                artistOut,
                albumOut,
                trackOut,
                _removeCover ? null : _coverPath,
                _removeCover,
                WriteBox.IsChecked == true,
                Reset: false,
                renamePattern,
                customName,
                CoverChanged: _coverModified);
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            Choice = new Outcome(null, null, null, null, null, false, false, Reset: true, null, null);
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
