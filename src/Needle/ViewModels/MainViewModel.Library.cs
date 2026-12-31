using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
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
        private bool _choosingFolder;
        private bool _hasMusicFolder;

        /// <summary>Cached so UI state checks never block on a sleeping drive or network share.</summary>
        internal void RefreshHasMusicFolder()
        {
            try
            {
                _hasMusicFolder = !string.IsNullOrWhiteSpace(_settings.MusicFolder)
                    && Directory.Exists(_settings.MusicFolder);
            }
            catch { _hasMusicFolder = false; }
        }
        public sealed record SortChoice(string Label, SortField Field);

        public IReadOnlyList<SortChoice> SortChoices { get; } = new[]
        {
            new SortChoice("Default order", SortField.TrackOrder),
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
                    OnPropertyChanged(nameof(SelectedSortChoice));
                    OnPropertyChanged(nameof(IsTitleSort));
                    OnPropertyChanged(nameof(IsAlbumSort));
                    OnPropertyChanged(nameof(IsDurationSort));
                    RefreshDisplayedTracks();
                }
            }
        }

        public bool IsTitleSort => EffectiveSortField == Models.SortField.Title;
        public bool IsAlbumSort => EffectiveSortField == Models.SortField.Album;
        public bool IsDurationSort => EffectiveSortField == Models.SortField.Duration;

        /// <summary>Clicking the active column reverses it; clicking another column sorts by it ascending.</summary>
        private void SortBy(SortField field)
        {
            if (IsOrderedListPage)
            {
                if (_orderedPageSortField == field)
                    _orderedPageSortAscending = !_orderedPageSortAscending;
                else
                {
                    _orderedPageSortField = field;
                    _orderedPageSortAscending = true;
                }
                OnPropertyChanged(nameof(IsTitleSort));
                OnPropertyChanged(nameof(IsAlbumSort));
                OnPropertyChanged(nameof(IsDurationSort));
                OnPropertyChanged(nameof(EffectiveSortAscending));
                RefreshDisplayedTracks();
                return;
            }

            if (SortField == field)
            {
                SortAscending = !SortAscending;
                return;
            }
            SortField = field;
            SortAscending = true;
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
                    RefreshHasMusicFolder();
                    SaveSettingsSafe();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsDownloadFolderInLibrary));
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
            RefreshHasMusicFolder();
            ReloadFromDatabase();
            RefreshPlaylists();
            RestoreQueueState();

            if (HasMusicFolder)
                _scanner.ConfigureWatcher(_settings.MusicFolder, _settings.WatchFolderChanges);

            // Songs without a measurement (new, changed or cleared by a schema update) get one
            // in the background when normalization is on, so playback levels even out by themselves.
            if (_settings.NormalizeVolume && _allTracks.Any(t => t.LoudnessRmsDb == null))
                _ = AnalyzeLoudnessAsync();
        }

        private int _artistImageGeneration;
        private bool _windowRendered;
        private bool _warmupPending;
        private bool _artistImagesPending;

        /// <summary>Starts the background work held back during the first frame: home artwork,
        /// artist mosaics and library thumbnails.</summary>
        internal void NotifyWindowRendered()
        {
            if (_windowRendered)
                return;
            Needle.App.Trace("NotifyWindowRendered");
            _windowRendered = true;
            var pendingArtwork = _pendingRestoredArtwork;
            _pendingRestoredArtwork = null;
            if (pendingArtwork != null && ReferenceEquals(CurrentTrack, pendingArtwork))
            {
                try { CurrentArtwork = _artwork.LoadImage(pendingArtwork.ArtworkPath, 600); } catch { }
            }
            FlushPendingShelfArtwork();
            if (_artistImagesPending)
            {
                _artistImagesPending = false;
                ApplyArtistImages();
            }
            if (_warmupPending)
            {
                _warmupPending = false;
                QueueArtworkWarmup();
            }
        }

        /// <summary>Gives every artist its picture: the chosen one, or one built from the artist's covers.
        /// Mosaics are rendered off the UI thread and only the finished images are assigned back.</summary>
        private void ApplyArtistImages()
        {
            var generation = Interlocked.Increment(ref _artistImageGeneration);
            if (!_windowRendered)
            {
                _artistImagesPending = true;
                return;
            }
            var chosen = _db.GetArtistImages();
            var work = Artists.Select(artist =>
            {
                var path = chosen.TryGetValue(artist.Artist, out var p) && File.Exists(p) ? p : null;
                var covers = path == null
                    ? _allTracks.Where(t => ArtistNames.Split(t.Artist).Contains(artist.Artist, StringComparer.OrdinalIgnoreCase))
                                .Select(t => t.ArtworkPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : new List<string?> { path };
                return (artist, covers);
            }).ToList();

            _ = Task.Run(() =>
            {
                using var background = BackgroundPriority.Lower();
                var results = new List<(ArtistGroup Artist, ImageSource? Image)>();
                foreach (var (artist, covers) in work)
                {
                    if (generation != Volatile.Read(ref _artistImageGeneration))
                        return;
                    results.Add((artist, _artwork.LoadArtistImage(artist.Artist, covers)));
                }
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (generation != Volatile.Read(ref _artistImageGeneration))
                        return;
                    foreach (var (artist, image) in results)
                        artist.Image = image;
                    // The open artist header binds these computed properties, not only the tile.
                    OnPropertyChanged(nameof(PageArtwork));
                    OnPropertyChanged(nameof(PageTile));
                }));
            });
        }

        private void ChooseArtistImage(ArtistGroup? artist)
        {
            if (artist == null) return;
            var dialog = new OpenFileDialog
            {
                Title = "Choose a picture for " + artist.Artist,
                Filter = "Pictures|*.jpg;*.jpeg;*.png;*.webp;*.bmp"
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

        private void ReloadFromDatabase(Dictionary<string, string>? adoptedPaths = null)
        {
            _allTracks.Clear();
            _rawTags.Clear();
            _rawTrackNumbers.Clear();
            _rawArtworkPaths.Clear();
            Needle.App.Trace("Reload start");
            var tracks = _db.GetAllTracks();
            Needle.App.Trace("GetAllTracks");
            foreach (var t in tracks)
            {
                // The database holds the raw tags; keep them so overrides and cleaning can be redone.
                _rawTags[t.FilePath] = (t.Title, t.Artist, t.Album);
                _rawTrackNumbers[t.FilePath] = t.TrackNumber;
                _rawArtworkPaths[t.FilePath] = t.ArtworkPath;
                _allTracks.Add(t);
            }

            ApplyMetadata();
            Needle.App.Trace("ApplyMetadata");
            RebuildGroups();
            Needle.App.Trace("RebuildGroups");
            RefreshDisplayedTracks();
            RefreshHome();
            Needle.App.Trace("RefreshHome");
            ReconcileQueueAndPlaylistAfterReload(adoptedPaths);
            Needle.App.Trace("Reconcile");
        }

        /// <summary>
        /// A rescan rebuilds every Track as a new instance, so the queue and the open playlist
        /// (which hold their own references) can be left pointing at stale, possibly deleted,
        /// entries. Re-point rows adopted during the scan (a file renamed in Explorer), drop
        /// what genuinely no longer exists, and swap survivors for the fresh instances — the
        /// same reconciliation RestoreQueueState already does on startup.
        /// </summary>
        private void ReconcileQueueAndPlaylistAfterReload(Dictionary<string, string>? adoptedPaths = null)
        {
            var originalCurrent = CurrentTrack;
            var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
                byPath.TryAdd(t.FilePath, t);

            if (adoptedPaths is { Count: > 0 })
            {
                var remapped = new Dictionary<string, string>(adoptedPaths, StringComparer.OrdinalIgnoreCase);
                _queue.RemapTrackPaths(remapped, byPath);
                if (CurrentTrack != null
                    && remapped.TryGetValue(CurrentTrack.FilePath, out var adoptedCurrent)
                    && byPath.TryGetValue(adoptedCurrent, out var adoptedTrack))
                {
                    CurrentTrack = adoptedTrack;
                }
            }

            var staleQueueIndices = new List<int>();
            for (var i = 0; i < _queue.Items.Count; i++)
            {
                if (!byPath.ContainsKey(_queue.Items[i].FilePath))
                    staleQueueIndices.Add(i);
            }
            if (staleQueueIndices.Count > 0)
                RemoveQueueTracksAt(staleQueueIndices);

            // Survivors still point at the pre-reload instances; swap them for the fresh ones so
            // a favorite, play count or tag edit made afterwards is reflected in the queue too.
            _queue.ReplaceSurvivingInstances(byPath);
            SyncQueueObservable();

            // CurrentTrack is its own field, not read live from the queue; re-point it too so
            // the player bar reflects any change made to the track while it keeps playing.
            if (CurrentTrack != null && byPath.TryGetValue(CurrentTrack.FilePath, out var currentFresh)
                && !ReferenceEquals(currentFresh, CurrentTrack))
            {
                CurrentTrack = currentFresh;
            }
            // Runs for both renames and plain rescans: keep the active listen and the player's
            // reported path aligned with the new Track instance so history and end callbacks work.
            if (originalCurrent != null && CurrentTrack != null)
            {
                _history.UpdateActiveTrack(CurrentTrack);
                _player.UpdateCurrentFilePath(CurrentTrack.FilePath);
                if (!string.Equals(originalCurrent.ArtworkPath, CurrentTrack.ArtworkPath, StringComparison.OrdinalIgnoreCase))
                {
                    try { CurrentArtwork = _artwork.LoadImage(CurrentTrack.ArtworkPath, 600) ?? CurrentTrack.Thumbnail; }
                    catch { }
                }
                LoadLyrics(CurrentTrack);
            }
            NotifyCurrentTrackChanged();
            MarkPlayingTrack(CurrentTrack);

            if (SelectedPlaylist != null)
                RefreshSelectedPlaylistTracks();
        }

        private int _artworkWarmupGeneration;

        private void QueueArtworkWarmup()
        {
            var generation = Interlocked.Increment(ref _artworkWarmupGeneration);
            if (!_windowRendered)
            {
                _warmupPending = true;
                return;
            }
            var tracks = _allTracks
                .Where(t => !string.IsNullOrEmpty(t.ArtworkPath) && t.Thumbnail == null)
                .ToList();
            var albums = Albums
                .Where(a => !string.IsNullOrEmpty(a.ArtworkPath) && a.CoverImage == null)
                .ToList();
            if (tracks.Count == 0 && albums.Count == 0)
                return;

            _ = Task.Run(async () =>
            {
                using var background = BackgroundPriority.Lower();
                // Let any pending first-frame work settle before decoding covers.
                await Task.Delay(100).ConfigureAwait(false);
                if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                    return;

                // Many tracks share one cover; decode each path once and fan the image out.
                var trackImages = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);
                foreach (var track in tracks)
                {
                    if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                        return;
                    var path = track.ArtworkPath!;
                    if (!trackImages.TryGetValue(path, out var image))
                    {
                        image = _artwork.LoadImage(path, 96);
                        trackImages[path] = image;
                    }
                    if (image == null)
                        continue;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation == Volatile.Read(ref _artworkWarmupGeneration))
                            track.Thumbnail = image;
                    }));
                }

                var albumImages = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);
                foreach (var album in albums)
                {
                    if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                        return;
                    var path = album.ArtworkPath!;
                    if (!albumImages.TryGetValue(path, out var image))
                    {
                        image = _artwork.LoadImage(path, 224);
                        albumImages[path] = image;
                    }
                    if (image == null)
                        continue;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation == Volatile.Read(ref _artworkWarmupGeneration))
                            album.CoverImage = image;
                    }));
                }

                // Home shelves snapshot album covers at build time, and the page header
                // binds computed properties: refresh both once the warmup has completed.
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (generation != Volatile.Read(ref _artworkWarmupGeneration))
                        return;
                    RefreshHome();
                    OnPropertyChanged(nameof(PageArtwork));
                    OnPropertyChanged(nameof(PageTile));
                }));
            });
        }

        private void RebuildGroups()
        {
            var selectedAlbumKey = SelectedAlbum?.Album;
            var selectedAlbumArtist = SelectedAlbum?.Artist;
            var selectedArtistKey = SelectedArtist?.Artist;
            var selectedFolderKey = SelectedFolder?.FolderPath;
            // Keep track of the selected groups' files so editing an album or artist name
            // follows the renamed group instead of kicking the user back to the grid.
            var selectedAlbumPaths = SelectedAlbum?.Tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var selectedArtistPaths = SelectedArtist?.Tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var selectedFolderPaths = SelectedFolder?.Tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Only real, multi-track releases form albums. A lone song — whether it carries an
            // album tag for a single release or none at all — stays a song everywhere in the app.
            Albums.Clear();
            foreach (var g in _allTracks
                .Where(t => !string.IsNullOrWhiteSpace(t.Album))
                .GroupBy(t => t.Album.Trim()
                            + "\0" + ArtistNames.Lead(string.IsNullOrWhiteSpace(t.Artist) ? "Unknown Artist" : t.Artist),
                    StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= 2)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var parts = g.Key.Split('\0');
                var albumName = parts[0];
                var artistName = parts.Length > 1 ? parts[1] : "Unknown Artist";
                var list = g.OrderBy(t => t.TrackNumber == 0 ? int.MaxValue : t.TrackNumber)
                            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                var artPath = list.FirstOrDefault(t => !string.IsNullOrEmpty(t.ArtworkPath))?.ArtworkPath;
                Albums.Add(new AlbumGroup
                {
                    Album = albumName,
                    Artist = artistName,
                    ArtworkPath = artPath,
                    Tracks = list
                });
            }

            // A song with several singers belongs to each of them.
            var albumByTrack = new Dictionary<Track, AlbumGroup>(ReferenceEqualityComparer.Instance);
            foreach (var album in Albums)
                foreach (var t in album.Tracks)
                    albumByTrack[t] = album;

            Artists.Clear();
            foreach (var g in _allTracks
                .SelectMany(t => ArtistNames.Split(t.Artist).DefaultIfEmpty("Unknown Artist").Select(name => (name, track: t)))
                .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var list = g.Select(x => x.track).OrderBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(t => t.TrackNumber)
                            .ToList();
                var artistAlbums = new HashSet<AlbumGroup>();
                foreach (var t in list)
                    if (albumByTrack.TryGetValue(t, out var album))
                        artistAlbums.Add(album);
                Artists.Add(new ArtistGroup
                {
                    Artist = g.Key,
                    Tracks = list,
                    AlbumCount = artistAlbums.Count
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

            // An open album/artist/folder page must follow the rebuilt group instances,
            // otherwise it keeps showing the orphaned pre-rescan tracks and artwork.
            if (selectedAlbumKey != null)
                SelectedAlbum = Albums.FirstOrDefault(a => string.Equals(a.Album, selectedAlbumKey, StringComparison.OrdinalIgnoreCase)
                                                       && string.Equals(a.Artist, selectedAlbumArtist, StringComparison.OrdinalIgnoreCase))
                    ?? Albums.FirstOrDefault(a => string.Equals(a.Album, selectedAlbumKey, StringComparison.OrdinalIgnoreCase))
                    ?? Albums.FirstOrDefault(a => a.Tracks.Any(t => selectedAlbumPaths!.Contains(t.FilePath)));
            if (selectedArtistKey != null)
                SelectedArtist = Artists.FirstOrDefault(a => string.Equals(a.Artist, selectedArtistKey, StringComparison.OrdinalIgnoreCase))
                    ?? Artists.FirstOrDefault(a => a.Tracks.Any(t => selectedArtistPaths!.Contains(t.FilePath)));
            if (selectedFolderKey != null)
                SelectedFolder = Folders.FirstOrDefault(f => string.Equals(f.FolderPath, selectedFolderKey, StringComparison.OrdinalIgnoreCase))
                    ?? Folders.FirstOrDefault(f => f.Tracks.Any(t => selectedFolderPaths!.Contains(t.FilePath)));
            if (selectedAlbumKey != null || selectedArtistKey != null || selectedFolderKey != null)
                RefreshDisplayedTracks();

            QueueArtworkWarmup();
        }

        public async Task ChooseMusicFolderAsync()
        {
            // The folder waits below yield the UI thread; a second Change click must not
            // interleave a second purge/rescan with the first invocation's scan.
            if (_choosingFolder)
                return;
            _choosingFolder = true;
            try { await ChooseMusicFolderCoreAsync(); }
            finally { _choosingFolder = false; }
        }

        private async Task ChooseMusicFolderCoreAsync()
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

                await WaitForScanToFinishAsync();

                var oldFolder = MusicFolder;
                var hasOldFolder = !string.IsNullOrWhiteSpace(oldFolder);
                var textualSame = hasOldFolder && TextualSameFolder(oldFolder!, newFolder);
                var canonicalSame = hasOldFolder && IsSameFolder(oldFolder!, newFolder);

                if (canonicalSame && !textualSame)
                {
                    // Same physical folder reached through a link: keeping the stored
                    // textual root avoids re-indexing every file under the alias path.
                    if (!_scanner.IsWatching)
                        _scanner.ConfigureWatcher(MusicFolder, WatchFolderChanges);
                    StatusMessage = "That is already your music folder, reached through a link. Nothing changed.";
                    return;
                }

                if (hasOldFolder && !canonicalSame)
                {
                    var confirm = new Needle.Views.ConfirmDialog(
                        "Change music folder?",
                        "Tracks, favorites, play counts and playlist entries from the current folder will be removed from the library. The audio files themselves are not touched. Removed favorites and playlist entries cannot be restored.",
                        "Change folder",
                        danger: true) { Owner = Application.Current?.MainWindow };

                    if (confirm.ShowDialog() != true)
                        return;

                    await WaitForScanToFinishAsync();

                    // One transaction purges the old folder and stores the new one, so a
                    // crash or failure cannot leave the setting and the library diverged.
                    try { _db.RemoveTracksUnderFolder(oldFolder!, newFolder, newFolder); }
                    catch (Exception ex)
                    {
                        StatusMessage = $"Could not change the music folder: {ex.Message}";
                        return;
                    }

                    _settings.MusicFolder = newFolder;
                    RefreshHasMusicFolder();
                    ReloadFromDatabase();
                    ResetPlaybackAfterLibraryPurge();
                    OnPropertyChanged(nameof(MusicFolder));
                    UpdatePageState();
                }
                else
                {
                    // First folder, or the same folder re-picked: persist with a checked save.
                    _settings.MusicFolder = newFolder;
                    try { _db.SaveSettings(_settings); }
                    catch (Exception ex)
                    {
                        _settings.MusicFolder = oldFolder;
                        StatusMessage = $"The new folder was not saved: {ex.Message}";
                        return;
                    }
                    RefreshHasMusicFolder();
                    OnPropertyChanged(nameof(MusicFolder));
                    UpdatePageState();
                }

                _scanner.ConfigureWatcher(MusicFolder, WatchFolderChanges);
                await RescanLibraryAsync();
            }
        }

        private async Task WaitForScanToFinishAsync()
        {
            while (IsScanning)
            {
                StatusMessage = "Waiting for the current scan to finish…";
                await Task.Delay(200);
            }
        }

        private static bool TextualSameFolder(string a, string b)
        {
            static string Textual(string p)
            {
                try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
                catch { return p.TrimEnd('\\', '/'); }
            }

            return string.Equals(Textual(a), Textual(b), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSameFolder(string a, string b)
        {
            if (TextualSameFolder(a, b))
                return true;
            return string.Equals(CanonicalFolderPath(a), CanonicalFolderPath(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string CanonicalFolderPath(string path)
        {
            try
            {
                var final = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                return LongFolderPath(final?.FullName ?? path).TrimEnd('\\', '/');
            }
            catch
            {
                return LongFolderPath(path).TrimEnd('\\', '/');
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetLongPathNameW(string shortPath, StringBuilder? longPath, int bufferLength);

        private static string LongFolderPath(string path)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                var length = GetLongPathNameW(path, buffer, buffer.Capacity);
                if (length == 0)
                    return path;
                if (length >= buffer.Capacity)
                {
                    if (length > 32768)
                        return path;
                    buffer = new StringBuilder(length + 1);
                    length = GetLongPathNameW(path, buffer, buffer.Capacity);
                    if (length == 0 || length >= buffer.Capacity)
                        return path;
                }
                return buffer.ToString();
            }
            catch
            {
                return path;
            }
        }

        private bool _rescanRequestedDuringScan;

        public async Task RescanLibraryAsync()
        {
            if (string.IsNullOrWhiteSpace(MusicFolder) || !Directory.Exists(MusicFolder))
            {
                RefreshHasMusicFolder();
                UpdatePageState();
                StatusMessage = "Select a valid music folder first.";
                return;
            }

            if (IsScanning)
            {
                _rescanRequestedDuringScan = true;
                return;
            }
            IsScanning = true;
            _rescanRequestedDuringScan = false;
            StatusMessage = "Scanning music folder...";

            try
            {
                var (added, updated, removed, complete, adoptedPaths) = await _scanner.ScanFolderAsync(MusicFolder);
                ReloadFromDatabase(adoptedPaths);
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
                // A file changed while this scan ran must not be silently lost: run one more pass.
                if (_rescanRequestedDuringScan)
                {
                    _rescanRequestedDuringScan = false;
                    SafeBeginInvoke(() => _ = RescanLibraryAsync());
                }
            }
        }

        private void OnLibraryFolderChanged(object? sender, EventArgs e)
        {
            RefreshHasMusicFolder();
            UpdatePageState();
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (string.IsNullOrWhiteSpace(MusicFolder))
                        return;
                    if (IsScanning)
                        _rescanRequestedDuringScan = true;
                    else
                        await RescanLibraryAsync();
                }));
            }
            catch { }
        }

        private IEnumerable<Track> ApplySort(IEnumerable<Track> tracks, SortField field, bool ascending)
        {
            // Track order means the order the library, album or playlist was read in, with no column sort.
            if (field == SortField.TrackOrder)
                return ascending ? tracks : tracks.Reverse();

            Func<Track, object> keySelector = field switch
            {
                SortField.Artist => t => t.Artist,
                SortField.Album => t => t.Album,
                SortField.Duration => t => t.DurationSeconds,
                SortField.DateAdded => t => t.DateAddedUtc,
                SortField.PlayCount => t => t.PlayCount,
                _ => t => t.Title
            };

            return ascending
                ? tracks.OrderBy(keySelector)
                : tracks.OrderByDescending(keySelector);
        }

    }
}
