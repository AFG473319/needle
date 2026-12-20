using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    /// <summary>How a track looks in the app: its raw tag, an override if there is one, else the cleaned tag.</summary>
    public partial class MainViewModel
    {
        private readonly MetadataCleanerService _cleaner = new();
        private Dictionary<string, DatabaseService.Override> _overrides = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Title, string Artist, string Album)> _rawTags = new(StringComparer.OrdinalIgnoreCase);

        public bool CleanMetadata
        {
            get => _settings.CleanMetadata;
            set
            {
                if (_settings.CleanMetadata == value) return;
                _settings.CleanMetadata = value;
                _db.SaveSettings(_settings);
                OnPropertyChanged();
                RecleanLibrary();
            }
        }

        /// <summary>Extra site names or notes to strip, one per line.</summary>
        public string WatermarkBlocklist
        {
            get => _settings.WatermarkBlocklist;
            set
            {
                if (_settings.WatermarkBlocklist == value) return;
                _settings.WatermarkBlocklist = value;
                _db.SaveSettings(_settings);
                OnPropertyChanged();
            }
        }

        /// <summary>The tags currently shown for a track, before any edit dialog changes them.</summary>
        public DatabaseService.Override EffectiveTags(Track t) => new(t.Title, t.Artist, t.Album);

        private void ApplyMetadata()
        {
            _overrides = _db.GetOverrides();
            var words = MetadataCleanerService.ParseBlocklist(_settings.WatermarkBlocklist);
            var clean = _settings.CleanMetadata;

            foreach (var t in _allTracks)
            {
                if (!_rawTags.TryGetValue(t.FilePath, out var raw))
                    continue;

                if (_overrides.TryGetValue(t.FilePath, out var ov))
                {
                    t.Title = ov.Title; t.Artist = ov.Artist; t.Album = ov.Album;
                    continue;
                }

                if (!clean)
                {
                    t.Title = raw.Title; t.Artist = raw.Artist; t.Album = raw.Album;
                    continue;
                }

                var (title, artist) = _cleaner.CleanTitle(raw.Title, raw.Artist, t.FilePath, words);
                t.Title = title;
                t.Artist = _cleaner.CleanName(artist, words);
                t.Album = _cleaner.CleanAlbum(raw.Album, words);
            }
        }

        /// <summary>Tracks loaded from the database elsewhere (playlists, queue) are swapped for the library's copies, which carry the effective tags.</summary>
        private List<Track> WithEffectiveTags(IEnumerable<Track> tracks)
            => tracks.Select(t => _allTracks.FirstOrDefault(l => l.FilePath.Equals(t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t).ToList();

        public RelayCommand RecleanCommand { get; private set; } = null!;
        public string BlocklistDraft { get; set; } = string.Empty;

        private void InitMetadataCommands()
        {
            BlocklistDraft = _settings.WatermarkBlocklist;
            RecleanCommand = new RelayCommand(() =>
            {
                WatermarkBlocklist = BlocklistDraft.Trim();
                _overrides = _db.GetOverrides();
                RecleanLibrary();
                StatusMessage = "Library re-checked.";
            });
        }

        private void RecleanLibrary()
        {
            ApplyMetadata();
            RebuildGroups();
            RefreshDisplayedTracks();
            RefreshHome();
        }

        public void EditTracks(IReadOnlyList<Track> tracks)
        {
            if (tracks.Count == 0) return;
            var first = tracks[0];
            var one = tracks.Count == 1;
            var dialog = new Views.EditDialog(
                one ? "Edit info" : $"Edit {tracks.Count} tracks",
                one ? first.Title : null, first.Artist, first.Album)
            {
                Owner = Application.Current.MainWindow
            };
            dialog.OnlineRequested += () => LookUpOnline(dialog, tracks);
            if (dialog.ShowDialog() != true) return;

            var result = dialog.Choice;
            if (result == null) return;
            var wrote = 0;
            var failed = 0;
            foreach (var t in tracks)
            {
                var tags = EffectiveTagsBeforeEdit(t);
                if (result.Reset) _db.SaveOverride(t.FilePath, null);
                else
                {
                    var updated = new DatabaseService.Override(result.Title ?? tags.Title, result.Artist ?? tags.Artist, result.Album ?? tags.Album);
                    _db.SaveOverride(t.FilePath, updated);
                    if (result.WriteToFiles)
                    {
                        if (WriteTags(t, updated)) wrote++;
                        else failed++;
                    }
                }
            }

            RecleanLibrary();
            OnPropertyChanged(nameof(PageTitle));
            StatusMessage = failed > 0
                ? $"{failed} file(s) could not be changed (read-only or unsupported). The library was updated anyway."
                : wrote > 0 ? $"Saved. Tags written to {wrote} file(s)." : "Info updated.";
        }

        private DatabaseService.Override EffectiveTagsBeforeEdit(Track t) => new(t.Title, t.Artist, t.Album);

        // The opt-in path: tag fields only, and only when the file can be opened for writing.
        private static bool WriteTags(Track t, DatabaseService.Override tags)
        {
            try
            {
                if (string.IsNullOrEmpty(t.FilePath) || !System.IO.File.Exists(t.FilePath)) return false;
                using var file = TagLib.File.Create(t.FilePath);
                file.Tag.Title = tags.Title;
                file.Tag.Performers = string.IsNullOrWhiteSpace(tags.Artist) || tags.Artist == "Unknown Artist" ? Array.Empty<string>() : new[] { tags.Artist };
                file.Tag.Album = tags.Album == "Unknown Album" ? string.Empty : tags.Album;
                file.Save();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>MusicBrainz lookup started from the edit dialog; applies only after the user confirms a release.</summary>
        private void LookUpOnline(Views.EditDialog dialog, IReadOnlyList<Track> seed)
        {
            var online = new OnlineMetadataService(System.IO.Path.Combine(_db.ArtworkCacheDirectory, "online"));
            var window = new Views.OnlineLookupWindow(dialog.Artist, dialog.Album, online) { Owner = dialog };
            try
            {
                if (window.ShowDialog() != true || window.Confirmed == null) return;

                var release = window.Confirmed;
                // Every track that shares this album gets the release's artist and album.
                var albumKey = seed[0].Album;
                var targets = _allTracks.Where(t => t.Album.Equals(albumKey, StringComparison.OrdinalIgnoreCase)).ToList();
                if (targets.Count == 0) targets = seed.ToList();

                foreach (var t in targets)
                {
                    var number = window.TrackTitles.TryGetValue(t.TrackNumber, out var title) ? title : t.Title;
                    _db.SaveOverride(t.FilePath, new DatabaseService.Override(number, release.Artist, release.Title));
                }

                if (window.CoverPath != null)
                {
                    foreach (var t in targets)
                    {
                        _db.SetArtworkPath(t.FilePath, window.CoverPath);
                        t.ArtworkPath = window.CoverPath;
                        t.Thumbnail = _artwork.LoadImage(window.CoverPath, 96);
                    }
                }

                RecleanLibrary();
                StatusMessage = $"Updated {targets.Count} track(s) from MusicBrainz.";
                if (dialog.IsVisible) dialog.DialogResult = true;
            }
            finally
            {
                online.Dispose();
            }
        }
    }
}
