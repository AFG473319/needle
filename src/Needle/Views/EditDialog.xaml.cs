using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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
        /// <summary>What the user chose. Null text/track values mean "leave that tag unchanged";
        /// an empty Artist/Album string explicitly clears that tag on every selected song.</summary>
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
            bool CoverChanged = false,
            string? TitleFind = null,
            string? TitleReplace = null,
            int? RenumberStart = null);

        public sealed record RenameChoice(string Label, string Pattern);

        public Outcome? Choice { get; private set; }
        public string SongTitle => TitleBox.Text.Trim();
        public string Artist => ArtistBox.Text.Trim();
        public string Album => AlbumBox.Text.Trim();
        public string? PendingCoverPath => _coverPath;

        private readonly bool _single;
        private readonly string _artist;
        private readonly string _album;
        private readonly string _initialTrackText;
        private readonly string _extension;
        private readonly string _currentDir;
        private readonly string _currentFileName;
        private readonly string _currentFileStem;
        private readonly bool _hasOverrides;
        private readonly IReadOnlyList<Track>? _tracks;
        private string? _coverPath;
        private bool _removeCover;
        private bool _coverModified;
        private bool _updatingName;
        private bool _nameManuallyEdited;
        private bool _clearArtist;
        private bool _clearAlbum;
        private bool _artistTouched;
        private bool _albumTouched;
        private string _savedArtistText = string.Empty;
        private string _savedAlbumText = string.Empty;
        private bool _batchToolsOpen;

        public event Action? OnlineRequested;

        /// <summary>When <paramref name="title"/> is null the dialog is in batch mode: untyped fields
        /// keep each track's own value and typed fields apply to every selected track.</summary>
        public EditDialog(
            string heading,
            string? title,
            string artist,
            string album,
            int trackNumber = 0,
            string? coverPath = null,
            IReadOnlyList<Track>? tracks = null,
            bool hasOverrides = false,
            string? contextNote = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _artist = artist ?? string.Empty;
            _album = album ?? string.Empty;
            _single = title != null;
            _tracks = tracks;
            _hasOverrides = hasOverrides;

            MaxHeight = Math.Max(420, Math.Min(780, SystemParameters.WorkArea.Height - 48));
            Heading.Text = heading;

            var pair = MetadataCleanerService.CleanArtistAndTitle(title ?? string.Empty, artist ?? string.Empty);
            TitleBox.Text = title != null ? pair.Title : string.Empty;
            ArtistBox.Text = _single
                ? (pair.Artist.Length > 0 ? pair.Artist : _artist)
                : artist ?? string.Empty;
            AlbumBox.Text = _album;

            // Batch mode edits shared fields by default; title/track tools sit in an optional section.
            SingleOnlyRow.Visibility = _single ? Visibility.Visible : Visibility.Collapsed;
            TrackErrorText.Visibility = Visibility.Collapsed;
            BatchHintText.Visibility = _single ? Visibility.Collapsed : Visibility.Visible;
            ClearArtistButton.Visibility = _single ? Visibility.Collapsed : Visibility.Visible;
            ClearAlbumButton.Visibility = _single ? Visibility.Collapsed : Visibility.Visible;
            BatchToolsCard.Visibility = _single ? Visibility.Collapsed : Visibility.Visible;
            _initialTrackText = _single && trackNumber > 0 ? trackNumber.ToString(CultureInfo.InvariantCulture) : string.Empty;
            TrackBox.Text = _initialTrackText;

            ArtistWatermark.Text = _single ? "Artist" : "Leave blank to keep each song's artist";
            AlbumWatermark.Text = _single ? "Album" : "Leave blank to keep each song's album";
            RemoveCoverButton.IsEnabled = !string.IsNullOrEmpty(coverPath);

            var currentPath = tracks is { Count: > 0 } ? tracks[0].FilePath : string.Empty;
            _currentDir = !string.IsNullOrEmpty(currentPath) ? Path.GetDirectoryName(currentPath) ?? string.Empty : string.Empty;
            _extension = !string.IsNullOrEmpty(currentPath) ? Path.GetExtension(currentPath) : ".mp3";
            _currentFileStem = !string.IsNullOrEmpty(currentPath)
                ? Path.GetFileNameWithoutExtension(currentPath)
                : (title != null ? pair.Title : "Track");
            _currentFileName = _currentFileStem + _extension;

            if (!string.IsNullOrEmpty(_currentDir))
            {
                var dirs = tracks?.Select(t => Path.GetDirectoryName(t.FilePath) ?? string.Empty)
                    .Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (dirs != null && dirs.Count > 1)
                {
                    LocationText.Text = $"{dirs.Count} folders";
                    LocationPanel.ToolTip = string.Join(Environment.NewLine, dirs.Take(8)) + (dirs.Count > 8 ? Environment.NewLine + "…" : string.Empty);
                }
                else
                {
                    LocationText.Text = _currentDir;
                    LocationPanel.ToolTip = _currentDir;
                }
            }
            else
            {
                LocationPanel.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(contextNote))
            {
                Note.Text = contextNote;
                Note.Foreground = (Brush)FindResource("TextSecondary");
                Note.Visibility = Visibility.Visible;
            }

            RenameLabel.Text = _single ? "File name on disk (optional)" : "File names on disk (optional)";
            NewFileNameLabel.Text = $"New file name ({_extension} added automatically)";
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
                : (_single
                    ? "No cover"
                    : (tracks != null && tracks.Any(t => !string.IsNullOrEmpty(t.ArtworkPath)) ? "Different covers (set one for all)" : "No cover"));
            RemoveCoverButton.IsEnabled = !string.IsNullOrEmpty(coverPath);

            if (!_single)
                OnlineButton.ToolTip = "Close this window and open online lookup for the selected songs right away";

            ResetButton.Visibility = _hasOverrides ? Visibility.Visible : Visibility.Collapsed;

            _artistTouched = false;
            _albumTouched = false;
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

        public static string ApplyTitleFindReplace(string source, string find, string? replace)
            => string.IsNullOrEmpty(find)
                ? source
                : source.Replace(find, replace ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        public void ApplyLookup(string artist, string album, string? title, int? trackNumber = null)
        {
            if (_clearArtist) ToggleClearArtist();
            if (_clearAlbum) ToggleClearAlbum();
            ArtistBox.Text = artist;
            AlbumBox.Text = album;
            _artistTouched = true;
            _albumTouched = true;
            Note.Text = "Filled from the confirmed online match — review the boxes and press Save.";
            Note.Foreground = (Brush)FindResource("Accent");
            Note.Visibility = Visibility.Visible;
            if (title != null && _single)
                TitleBox.Text = title;
            if (trackNumber is > 0 && _single)
                TrackBox.Text = trackNumber.Value.ToString(CultureInfo.InvariantCulture);
            _nameManuallyEdited = false;
            RefreshStemFromPattern();
            RefreshSaveState();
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
            CoverHintText.Text = "New cover ready — applied on Save";
            CoverHintText.Foreground = (Brush)FindResource("Accent");
            RemoveCoverButton.IsEnabled = true;
            RefreshSaveState();
        }

        private void ChooseCover_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose cover art",
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp|All files|*.*"
            };
            if (dialog.ShowDialog(this) != true)
                return;

            var jpeg = TrackFileEditorService.PrepareCoverJpeg(dialog.FileName);
            if (jpeg == null)
            {
                CoverHintText.Text = "That image couldn't be read — pick a JPG, PNG or BMP.";
                CoverHintText.Foreground = (Brush)FindResource("DangerBrush");
                return;
            }

            _coverPath = dialog.FileName;
            _removeCover = false;
            _coverModified = true;
            ShowCoverPreview(dialog.FileName);
            CoverHintText.Text = "New cover ready — applied on Save";
            CoverHintText.Foreground = (Brush)FindResource("Accent");
            RemoveCoverButton.IsEnabled = true;
            RefreshSaveState();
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
            RefreshSaveState();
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
            if (int.TryParse(TrackBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 9999)
                return n;
            return _tracks is { Count: > 0 } ? _tracks[0].TrackNumber : 0;
        }

        private void RenamePatternBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (RenamePatternBox.ItemsSource == null)
                return;
            _nameManuallyEdited = false;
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
                    _nameManuallyEdited = false;
                }
                else if (_single)
                {
                    NewFileNameLabel.Visibility = Visibility.Visible;
                    FileNameBox.Visibility = Visibility.Visible;
                    FileNameBox.IsReadOnly = false;
                    if (!_nameManuallyEdited)
                    {
                        var title = string.IsNullOrWhiteSpace(TitleBox.Text) ? _currentFileStem : TitleBox.Text.Trim();
                        FileNameBox.Text = TrackFileEditorService.BuildFileStem(pattern, title, ArtistBox.Text.Trim(), PreviewTrackNumber());
                    }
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

        private void TagField_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (RenamePatternBox == null || FileNameBox == null)
                return;
            if (ReferenceEquals(sender, ArtistBox)) _artistTouched = true;
            if (ReferenceEquals(sender, AlbumBox)) _albumTouched = true;
            ValidateTrackLive();
            if (SelectedRenamePattern() != TrackFileEditorService.RenameKeep && !_nameManuallyEdited)
                RefreshStemFromPattern();
            UpdateRenamePreview();
            RefreshSaveState();
            RefreshBatchToolsPreview();
        }

        private void FileNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_updatingName)
            {
                _nameManuallyEdited = true;
                UpdateRenamePreview();
                RefreshSaveState();
            }
        }

        private void UpdateRenamePreview()
        {
            if (RenamePreviewText == null)
                return;
            var pattern = SelectedRenamePattern();
            if (pattern == TrackFileEditorService.RenameKeep)
            {
                RenamePreviewText.Visibility = Visibility.Collapsed;
                RenamePreviewText.Text = string.Empty;
                return;
            }

            RenamePreviewText.Visibility = Visibility.Visible;
            if (WriteBox?.IsChecked != true)
            {
                RenamePreviewText.Text = "Turn on “Apply changes to the original audio files” above to rename files on disk.";
                return;
            }

            if (_single)
            {
                var stem = TrackFileEditorService.SanitizeFileStem(FileNameBox.Text);
                var candidate = TrackFileEditorService.ResolveCollisionFreeTarget(
                    _currentDir, stem, _extension, Path.Combine(_currentDir, _currentFileName),
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                var newName = Path.GetFileName(candidate);
                RenamePreviewText.Text = string.Equals(newName, _currentFileName, StringComparison.Ordinal)
                    ? $"Name is unchanged: {newName}"
                    : $"From: {_currentFileName}\nTo: {newName}";
                if (!string.Equals(newName, stem + _extension, StringComparison.OrdinalIgnoreCase))
                    RenamePreviewText.Text += "\nA file with that name already exists — a \" (2)\" suffix is used so nothing is overwritten.";
                return;
            }

            var targets = _tracks ?? (IReadOnlyList<Track>)Array.Empty<Track>();
            if (targets.Count == 0)
            {
                RenamePreviewText.Text = "Each file is renamed to the chosen pattern; duplicate names get a \" (2)\" suffix.";
                return;
            }

            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lines = new List<string>();
            foreach (var t in targets.Take(2))
            {
                var dir = Path.GetDirectoryName(t.FilePath) ?? string.Empty;
                var ext = Path.GetExtension(t.FilePath);
                var title = string.IsNullOrWhiteSpace(t.Title) ? "Track" : (FindTitleBox != null && FindTitleBox.Text.Length > 0 ? ApplyTitleFindReplace(t.Title, FindTitleBox.Text, ReplaceTitleBox?.Text) : t.Title);
                var artist = _clearArtist ? string.Empty : (string.IsNullOrWhiteSpace(ArtistBox.Text) ? t.Artist : ArtistBox.Text.Trim());
                var stem = TrackFileEditorService.BuildFileStem(pattern, title, artist, t.TrackNumber);
                var newPath = TrackFileEditorService.ResolveCollisionFreeTarget(dir, stem, ext, t.FilePath, reserved);
                lines.Add($"{Path.GetFileName(t.FilePath)}  →  {Path.GetFileName(newPath)}");
            }
            var suffix = targets.Count > 2 ? $"\n…and {targets.Count - 2} more. Existing files are never overwritten." : string.Empty;
            if (targets.Count <= 2)
                suffix = "\nExisting files are never overwritten (duplicate names get a \" (2)\" suffix).";
            RenamePreviewText.Text = string.Join("\n", lines) + suffix;
        }

        private void WriteBox_Changed(object sender, RoutedEventArgs e) => UpdateDestinationState();

        private bool TrackInputValid()
        {
            if (!_single) return true;
            var raw = TrackBox.Text.Trim();
            if (raw.Length == 0) return true;
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 9999;
        }

        private void ValidateTrackLive()
        {
            if (TrackErrorText == null || !_single) return;
            var ok = TrackInputValid();
            TrackErrorText.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (ok)
                TrackBox.ClearValue(Border.BorderBrushProperty);
            else
                TrackBox.BorderBrush = (Brush)FindResource("DangerBrush");
        }

        private bool StartNumberValid()
        {
            if (RenumberBox?.IsChecked != true) return true;
            return int.TryParse(StartNumberBox?.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 9999;
        }

        private void UpdateDestinationState()
        {
            if (SaveButton == null || WriteBox == null)
                return;
            var write = WriteBox.IsChecked == true;
            SaveButton.Content = write ? "Save to files" : "Save to library only";
            WriteNoteText.Text = write
                ? (_single
                    ? "Writes your tags, cover art and any new file name into the audio file. Sound quality is never changed."
                    : "Writes the changed fields to every selected audio file. Sound quality is never changed.")
                : (_single
                    ? "Files on disk stay unchanged — your edits are saved in Needle, including track number and cover."
                    : "Files on disk stay unchanged — your changes are saved in Needle only.");
            RenamePatternBox.IsEnabled = write;
            FileNameBox.IsEnabled = write;
            RenameCard.Opacity = 1;
            RefreshStemFromPattern();
            RefreshSaveState();
        }

        private void ClearArtist_Click(object sender, RoutedEventArgs e) => ToggleClearArtist();

        private void ClearAlbum_Click(object sender, RoutedEventArgs e) => ToggleClearAlbum();

        private void ToggleClearArtist()
        {
            var prevTouched = _artistTouched;
            _clearArtist = !_clearArtist;
            if (_clearArtist)
            {
                _savedArtistText = ArtistBox.Text;
                ArtistBox.Text = string.Empty;
                ArtistBox.IsReadOnly = true;
                ArtistWatermark.Text = "Artist will be cleared on Save";
                ArtistWatermark.Foreground = (Brush)FindResource("Accent");
                ClearArtistButton.Content = "Keep artist";
            }
            else
            {
                ArtistBox.IsReadOnly = false;
                _updatingName = true;
                try { ArtistBox.Text = _savedArtistText; } finally { _updatingName = false; }
                ArtistWatermark.Text = _single ? "Artist" : "Leave blank to keep each song's artist";
                ArtistWatermark.ClearValue(TextBlock.ForegroundProperty);
                ClearArtistButton.Content = "Clear";
                _artistTouched = prevTouched;
            }
            UpdateRenamePreview();
            RefreshSaveState();
        }

        private void ToggleClearAlbum()
        {
            var prevAlbumTouched = _albumTouched;
            _clearAlbum = !_clearAlbum;
            if (_clearAlbum)
            {
                _savedAlbumText = AlbumBox.Text;
                AlbumBox.Text = string.Empty;
                AlbumBox.IsReadOnly = true;
                AlbumWatermark.Text = "Album will be cleared on Save";
                AlbumWatermark.Foreground = (Brush)FindResource("Accent");
                ClearAlbumButton.Content = "Keep album";
            }
            else
            {
                AlbumBox.IsReadOnly = false;
                _updatingName = true;
                try { AlbumBox.Text = _savedAlbumText; } finally { _updatingName = false; }
                AlbumWatermark.Text = _single ? "Album" : "Leave blank to keep each song's album";
                AlbumWatermark.ClearValue(TextBlock.ForegroundProperty);
                ClearAlbumButton.Content = "Clear";
                _albumTouched = prevAlbumTouched;
            }
            RefreshSaveState();
        }

        private void BatchToolsToggle_Click(object sender, RoutedEventArgs e)
        {
            _batchToolsOpen = !_batchToolsOpen;
            BatchToolsPanel.Visibility = _batchToolsOpen ? Visibility.Visible : Visibility.Collapsed;
            BatchToolsChevron.Data = (Geometry)FindResource(_batchToolsOpen ? "I.ChevronDown" : "I.ChevronRight");
            RefreshBatchToolsPreview();
        }

        private void RenumberBox_Changed(object sender, RoutedEventArgs e)
        {
            if (StartNumberBox == null) return;
            StartNumberBox.IsEnabled = RenumberBox.IsChecked == true;
            if (RenumberBox.IsChecked == true && !_batchToolsOpen)
                BatchToolsToggle_Click(sender, e);
            StartNumberBox.ClearValue(Border.BorderBrushProperty);
            RefreshSaveState();
            RefreshBatchToolsPreview();
        }

        private void BatchTool_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshSaveState();
            RefreshBatchToolsPreview();
            UpdateRenamePreview();
        }

        private void RefreshBatchToolsPreview()
        {
            if (BatchToolsPreviewText == null || _single || _tracks == null || _tracks.Count == 0)
                return;

            var find = FindTitleBox?.Text ?? string.Empty;
            var renumber = RenumberBox?.IsChecked == true && StartNumberValid();
            if (find.Length == 0 && !renumber)
            {
                BatchToolsPreviewText.ClearValue(TextBlock.ForegroundProperty);
                BatchToolsPreviewText.Text = "Type a word to find above to see examples before saving.";
                return;
            }

            if (!StartNumberValid())
            {
                BatchToolsPreviewText.Text = "Starting track number must be between 0 and 9999.";
                BatchToolsPreviewText.Foreground = (Brush)FindResource("DangerBrush");
                return;
            }

            BatchToolsPreviewText.ClearValue(TextBlock.ForegroundProperty);
            var start = int.TryParse(StartNumberBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 1;
            var examples = new List<string>();
            for (var i = 0; i < _tracks.Count && examples.Count < 2; i++)
            {
                var t = _tracks[i];
                var title = find.Length > 0 ? ApplyTitleFindReplace(t.Title, find, ReplaceTitleBox?.Text) : t.Title;
                var num = renumber ? start + i : t.TrackNumber;
                if ((title != t.Title || num != t.TrackNumber) && examples.Count < 2)
                    examples.Add($"{title} (track {num})");
            }
            BatchToolsPreviewText.Text = examples.Count > 0
                ? "Will become: " + string.Join("   ·   ", examples)
                : "No titles change with this find text.";
        }

        private void RefreshSaveState()
        {
            if (SaveButton == null || WriteBox == null)
                return;
            ValidateTrackLive();
            var valid = TrackInputValid() && StartNumberValid();
            bool hasChanges;
            if (_single)
            {
                hasChanges = true; // Single Save may flush library-only edits into the file.
            }
            else
            {
                hasChanges = _clearArtist || _clearAlbum
                    || (_artistTouched && !string.IsNullOrWhiteSpace(ArtistBox.Text))
                    || (_albumTouched && !string.IsNullOrWhiteSpace(AlbumBox.Text))
                    || _coverModified
                    || (WriteBox.IsChecked == true && SelectedRenamePattern() != TrackFileEditorService.RenameKeep)
                    || (!string.IsNullOrEmpty(FindTitleBox?.Text))
                    || RenumberBox?.IsChecked == true;
            }
            SaveButton.IsEnabled = valid && hasChanges;
            SaveButton.ToolTip = !valid
                ? "Fix the highlighted number first."
                : (!hasChanges ? "Make a change above to enable Save." : null);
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

        /// <summary>Builds the chosen outcome, or returns null (and highlights the field) when
        /// a field fails validation. Separated from closing so tests can call it off-screen.</summary>
        internal Outcome? BuildOutcome()
        {
            int? trackOut = null;
            string? titleOut = null;
            string? artistOut = null;
            string? albumOut = null;
            if (_single)
            {
                if (!TrackInputValid())
                {
                    ValidateTrackLive();
                    TrackBox.Focus();
                    TrackBox.SelectAll();
                    return null;
                }
                var raw = TrackBox.Text.Trim();
                trackOut = raw.Length == 0
                    ? 0
                    : int.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);

                titleOut = TitleBox.Text.Trim();
                artistOut = ArtistBox.Text.Trim();
                albumOut = AlbumBox.Text.Trim();
            }
            else
            {
                artistOut = _clearArtist ? string.Empty : (_artistTouched && !string.IsNullOrWhiteSpace(ArtistBox.Text) ? ArtistBox.Text.Trim() : null);
                albumOut = _clearAlbum ? string.Empty : (_albumTouched && !string.IsNullOrWhiteSpace(AlbumBox.Text) ? AlbumBox.Text.Trim() : null);
            }

            string? titleFind = null;
            string? titleReplace = null;
            int? renumberStart = null;
            if (!_single)
            {
                if (!StartNumberValid())
                {
                    if (!_batchToolsOpen) BatchToolsToggle_Click(this, new RoutedEventArgs());
                    StartNumberBox.BorderBrush = (Brush)FindResource("DangerBrush");
                    RefreshBatchToolsPreview();
                    return null;
                }
                var find = FindTitleBox?.Text ?? string.Empty;
                if (find.Length > 0)
                {
                    titleFind = find;
                    titleReplace = ReplaceTitleBox?.Text ?? string.Empty;
                }
                if (RenumberBox?.IsChecked == true)
                    renumberStart = int.Parse(StartNumberBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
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
                CoverChanged: _coverModified,
                TitleFind: titleFind,
                TitleReplace: titleReplace,
                RenumberStart: renumberStart);
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            var confirm = new ConfirmDialog(
                "Revert to file tags?",
                "Library-only tag, track number and cover edits will be discarded and Needle will show the tags stored in the audio files again. Any unsaved box edits are discarded. Files on disk are not changed.",
                "Revert") { Owner = this };
            if (confirm.ShowDialog() != true)
                return;

            Choice = new Outcome(null, null, null, null, null, false, false, Reset: true, null, null);
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        /// <summary>Closes a modal batch edit dialog without applying box edits so the online
        /// lookup window can open immediately in front of the user instead of silently deferring.</summary>
        public void CloseForOnlineLookup()
        {
            DialogResult = false;
            Close();
        }

        private void Online_Click(object sender, RoutedEventArgs e) => OnlineRequested?.Invoke();
    }
}
