using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    public sealed partial class MainViewModel
    {

        // Music folder, library scans, sort order and the saved settings
        private bool _isScanning;
        public sealed record SortChoice(string Label, SortField Field);

        public IReadOnlyList<SortChoice> SortChoices { get; } = new[]
        {
            new SortChoice("Title", SortField.Title),
            new SortChoice("Artist", SortField.Artist),
            new SortChoice("Album", SortField.Album),
            new SortChoice("Length", SortField.Duration),
            new SortChoice("Recently added", SortField.DateAdded),
            new SortChoice("Most played", SortField.PlayCount)
        };

        public SortChoice SelectedSortChoice
        {
            get => SortChoices.First(c => c.Field == SortField);
            set
            {
                if (value != null && value.Field != SortField)
                    SortField = value.Field;
                OnPropertyChanged();
            }
        }
        public SortField SortField
        {
            get => _sortField;
            set
            {
                if (SetProperty(ref _sortField, value))
                {
                    _settings.SortField = value;
                    SaveSettingsSafe();
                    RefreshDisplayedTracks();
                }
            }
        }

        public bool SortAscending
        {
            get => _sortAscending;
            set
            {
                if (SetProperty(ref _sortAscending, value))
                {
                    _settings.SortAscending = value;
                    SaveSettingsSafe();
                    RefreshDisplayedTracks();
                }
            }
        }
        public bool IsScanning
        {
            get => _isScanning;
            set
            {
                if (SetProperty(ref _isScanning, value))
                    UpdatePageState();
            }
        }

        public string? MusicFolder
        {
            get => _settings.MusicFolder;
            set
            {
                if (_settings.MusicFolder != value)
                {
                    _settings.MusicFolder = value;
                    SaveSettingsSafe();
                    OnPropertyChanged();
                    UpdatePageState();
                }
            }
        }

        public bool MinimizeToTray
        {
            get => _settings.MinimizeToTray;
            set
            {
                if (_settings.MinimizeToTray != value)
                {
                    _settings.MinimizeToTray = value;
                    SaveSettingsSafe();
                    OnPropertyChanged();
                }
            }
        }

        public bool CloseToTray
        {
            get => _settings.CloseToTray;
            set
            {
                if (_settings.CloseToTray != value)
                {
                    _settings.CloseToTray = value;
                    SaveSettingsSafe();
                    OnPropertyChanged();
                }
            }
        }

        public bool WatchFolderChanges
        {
            get => _settings.WatchFolderChanges;
            set
            {
                if (_settings.WatchFolderChanges != value)
                {
                    _settings.WatchFolderChanges = value;
                    SaveSettingsSafe();
                    _scanner.ConfigureWatcher(_settings.MusicFolder, value);
                    OnPropertyChanged();
                }
            }
        }

        private void InitializeLibraryFromCache()
        {
            ReloadFromDatabase();
            RefreshPlaylists();
            RestoreQueueState();

            if (HasMusicFolder)
                _scanner.ConfigureWatcher(_settings.MusicFolder, _settings.WatchFolderChanges);

            RefreshWrappedYears();
            RefreshWrapped();
            RefreshHome();
        }

        /// <summary>Gives every artist its picture: the chosen one, or one built from the artist's covers.</summary>
        private void ApplyArtistImages()
        {
            var chosen = _db.GetArtistImages();
            foreach (var artist in Artists)
            {
                var path = chosen.TryGetValue(artist.Artist, out var p) && File.Exists(p) ? p : null;
                var covers = path == null
                    ? _allTracks.Where(t => t.Artist.Equals(artist.Artist, StringComparison.OrdinalIgnoreCase))
                                .Select(t => t.ArtworkPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : new List<string?> { path };
                artist.Image = _artwork.LoadArtistImage(artist.Artist, covers);
            }
        }

        private void ChooseArtistImage(ArtistGroup? artist)
        {
            if (artist == null) return;
            var dialog = new OpenFileDialog
            {
                Title = "Choose a picture for " + artist.Artist,
                Filter = "Pictures|*.jpg;*.jpeg;*.png;*.webp;*.bmp|All files|*.*"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var old = _db.GetArtistImages().GetValueOrDefault(artist.Artist);
                var path = _artwork.ImportArtistImage(artist.Artist, dialog.FileName);
                if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase))
                    _artwork.DeleteArtistImage(artist.Artist, old);
                _db.SetArtistImage(artist.Artist, path);
                artist.Image = _artwork.LoadImage(path, 300);
                OnPropertyChanged(nameof(PageArtwork));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                StatusMessage = "That picture could not be used.";
            }
        }

        private void ResetArtistImage(ArtistGroup? artist)
        {
            if (artist == null) return;
            _artwork.DeleteArtistImage(artist.Artist, _db.GetArtistImages().GetValueOrDefault(artist.Artist));
            _db.SetArtistImage(artist.Artist, null);
            ApplyArtistImages();
            OnPropertyChanged(nameof(PageArtwork));
        }

        private void ReloadFromDatabase()
        {
            _allTracks.Clear();
            var tracks = _db.GetAllTracks();
            foreach (var t in tracks)
            {
                // The database holds the raw tags; keep them so overrides and cleaning can be redone.
                _rawTags[t.FilePath] = (t.Title, t.Artist, t.Album);
                _allTracks.Add(t);
            }

            ApplyMetadata();
            RebuildGroups();
            RefreshDisplayedTracks();
            RefreshHome();
            QueueArtworkWarmup();
        }

        private int _artworkWarmupGeneration;

        private void QueueArtworkWarmup()
        {
            var generation = Interlocked.Increment(ref _artworkWarmupGeneration);
            var tracks = _allTracks
                .Where(t => !string.IsNullOrEmpty(t.ArtworkPath) && t.Thumbnail == null)
                .ToList();
            var albums = Albums
                .Where(a => !string.IsNullOrEmpty(a.ArtworkPath) && a.CoverImage == null)
                .ToList();
            if (tracks.Count == 0 && albums.Count == 0)
                return;

            _ = Task.Run(() =>
            {
                foreach (var track in tracks)
                {
                    if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                        return;
                    var image = _artwork.LoadImage(track.ArtworkPath, 96);
                    if (image == null)
                        continue;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation == Volatile.Read(ref _artworkWarmupGeneration))
                            track.Thumbnail = image;
                    }));
                }

                foreach (var album in albums)
                {
                    if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                        return;
                    var image = _artwork.LoadImage(album.ArtworkPath, 260);
                    if (image == null)
                        continue;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation == Volatile.Read(ref _artworkWarmupGeneration))
                            album.CoverImage = image;
                    }));
                }
            });
        }

        private void RebuildGroups()
        {
            Albums.Clear();
            foreach (var g in _allTracks
                .GroupBy(t => string.IsNullOrWhiteSpace(t.Album) ? "Unknown Album" : t.Album, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var list = g.OrderBy(t => t.TrackNumber == 0 ? int.MaxValue : t.TrackNumber)
                            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                var artPath = list.FirstOrDefault(t => !string.IsNullOrEmpty(t.ArtworkPath))?.ArtworkPath;
                Albums.Add(new AlbumGroup
                {
                    Album = g.Key,
                    Artist = list.FirstOrDefault()?.Artist ?? "Unknown Artist",
                    ArtworkPath = artPath,
                    Tracks = list
                });
            }

            // A song with several singers belongs to each of them.
            Artists.Clear();
            foreach (var g in _allTracks
                .SelectMany(t => ArtistNames.Split(t.Artist).DefaultIfEmpty("Unknown Artist").Select(name => (name, track: t)))
                .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var list = g.Select(x => x.track).OrderBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(t => t.TrackNumber)
                            .ToList();
                Artists.Add(new ArtistGroup
                {
                    Artist = g.Key,
                    Tracks = list,
                    AlbumCount = list.Select(t => t.Album).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                });
            }

            ApplyArtistImages();

            Folders.Clear();
            foreach (var g in _allTracks
                .GroupBy(t => t.FolderPath, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(g.Key);
                if (string.IsNullOrEmpty(name)) name = g.Key;
                Folders.Add(new FolderGroup
                {
                    FolderPath = g.Key,
                    DisplayName = name,
                    Tracks = g.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList()
                });
            }

            QueueArtworkWarmup();
        }

        public async Task ChooseMusicFolderAsync()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select your local music folder",
                Multiselect = false
            };

            if (!string.IsNullOrEmpty(MusicFolder) && Directory.Exists(MusicFolder))
                dialog.InitialDirectory = MusicFolder;

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                var newFolder = dialog.FolderName;
                if (!string.IsNullOrWhiteSpace(MusicFolder)
                    && !string.Equals(
                        Path.GetFullPath(MusicFolder).TrimEnd('\\', '/'),
                        Path.GetFullPath(newFolder).TrimEnd('\\', '/'),
                        StringComparison.OrdinalIgnoreCase))
                {
                    var confirm = new Needle.Views.ConfirmDialog(
                        "Change music folder?",
                        "Tracks, favorites, play counts and playlist entries from the current folder will be removed from the library. The audio files themselves are not touched. Removed favorites and playlist entries cannot be restored.",
                        "Change folder",
                        danger: true) { Owner = Application.Current?.MainWindow };

                    if (confirm.ShowDialog() != true)
                        return;
                }

                if (!string.IsNullOrWhiteSpace(MusicFolder))
                {
                    try { _db.RemoveTracksUnderFolder(MusicFolder, newFolder); }
                    catch (Exception ex)
                    {
                        StatusMessage = $"Could not remove the old folder from the library: {ex.Message}";
                        return;
                    }
                }

                MusicFolder = newFolder;
                _scanner.ConfigureWatcher(MusicFolder, WatchFolderChanges);
                await RescanLibraryAsync();
            }
        }

        public async Task RescanLibraryAsync()
        {
            if (string.IsNullOrWhiteSpace(MusicFolder) || !Directory.Exists(MusicFolder))
            {
                StatusMessage = "Select a valid music folder first.";
                return;
            }

            if (IsScanning) return;
            IsScanning = true;
            StatusMessage = "Scanning music folder...";

            try
            {
                var (added, updated, removed, complete) = await _scanner.ScanFolderAsync(MusicFolder);
                ReloadFromDatabase();
                RefreshPlaylists();
                StatusMessage = $"Scan complete · {added} added, {updated} updated, {removed} removed"
                    + (complete ? string.Empty : " · some folders could not be read and were left untouched");
            }
            catch (Exception ex)
            {
                StatusMessage = $"Scan error: {ex.Message}";
            }
            finally
            {
                IsScanning = false;
            }
        }

        private void OnLibraryFolderChanged(object? sender, EventArgs e)
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (!IsScanning && !string.IsNullOrWhiteSpace(MusicFolder))
                        await RescanLibraryAsync();
                }));
            }
            catch { }
        }

        private IEnumerable<Track> ApplySort(IEnumerable<Track> tracks)
        {
            Func<Track, object> keySelector = SortField switch
            {
                SortField.Artist => t => t.Artist,
                SortField.Album => t => t.Album,
                SortField.Duration => t => t.DurationSeconds,
                SortField.DateAdded => t => t.DateAddedUtc,
                SortField.PlayCount => t => t.PlayCount,
                _ => t => t.Title
            };

            return SortAscending
                ? tracks.OrderBy(keySelector)
                : tracks.OrderByDescending(keySelector);
        }

    }
}
