using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{

    public sealed partial class MainViewModel : ObservableObject, IDisposable
    {
        private readonly DatabaseService _db;
        private readonly ArtworkService _artwork;
        private readonly LibraryScannerService _scanner;
        private readonly AudioPlayerService _player;
        private readonly QueueService _queue;
        private readonly LyricsService _lyricsService;
        private readonly SleepTimerService _sleepTimer;
        private readonly ListeningHistoryService _history;
        private readonly WrappedService _wrappedService;
        private readonly DispatcherTimer _uiTimer;
        private readonly DispatcherTimer _volumeSaveTimer;

        private readonly List<Track> _allTracks = new List<Track>();
        internal IReadOnlyList<Track> AllTracks => _allTracks;
        private AppSettings _settings;
        private int _savePositionCounter;
        private volatile bool _disposed;
        private string? _startupNotice;
        private DateTime _lastPersistenceErrorUtc;
        private string _lastPersistenceError = string.Empty;

        /// <summary>A one-off message from database startup (backup restored, damaged file quarantined).</summary>
        internal string? StartupNotice => _startupNotice;

        private void SaveSettingsSafe()
        {
            try { _db.SaveSettings(_settings); }
            catch (Exception ex) { ReportPersistenceError("settings", ex); }
        }

        /// <summary>Surfaces a failed database write as a toast instead of dropping it silently.
        /// Repeats of the same failure are throttled so a locked database does not spam the UI.</summary>
        private void ReportPersistenceError(string action, Exception ex)
        {
            var key = action + "|" + ex.Message;
            var now = DateTime.UtcNow;
            if (key == _lastPersistenceError && (now - _lastPersistenceErrorUtc) < TimeSpan.FromMinutes(1))
                return;
            _lastPersistenceError = key;
            _lastPersistenceErrorUtc = now;
            var text = $"Could not save {action}: {ex.Message}";
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                try { dispatcher.BeginInvoke(new Action(() => StatusMessage = text)); } catch { }
            }
            else
            {
                StatusMessage = text;
            }
        }

        public event EventHandler? PlaybackVisualStateChanged;
        public event EventHandler<int>? ActiveLyricChanged;
        public event EventHandler? RequestPromptExit;
        public event Func<string, string, string, string, string?>? RequestTextPrompt;
        public ObservableCollection<Track> DisplayedTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<AlbumGroup> Albums { get; } = new ObservableCollection<AlbumGroup>();
        public ObservableCollection<ArtistGroup> Artists { get; } = new ObservableCollection<ArtistGroup>();
        public ObservableCollection<FolderGroup> Folders { get; } = new ObservableCollection<FolderGroup>();
        public ObservableCollection<Playlist> Playlists { get; } = new ObservableCollection<Playlist>();
        public ObservableCollection<Track> PlaylistTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<Track> QueueTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<LyricLine> Lyrics { get; } = new ObservableCollection<LyricLine>();
        public ObservableCollection<int> AvailableYears { get; } = new ObservableCollection<int>();
        public ObservableCollection<ShelfItem> RecentlyPlayed { get; } = new ObservableCollection<ShelfItem>();
        public ObservableCollection<ShelfItem> RecentlyAdded { get; } = new ObservableCollection<ShelfItem>();

        /// <summary>Always four slots; used for the 2x2 cover mosaic of a playlist.</summary>
        public BitmapImage?[] PlaylistCovers { get; } = new BitmapImage?[4];

        /// <summary>CurrentTitle/Artist/Album read straight off CurrentTrack's mutable fields.
        /// Raising them after an in-place tag edit or metadata re-clean keeps the player bar,
        /// Now Playing, detail panel, tray and SMTC in sync without reassigning CurrentTrack.</summary>
        internal void NotifyCurrentTrackChanged()
        {
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(CurrentArtist));
            OnPropertyChanged(nameof(CurrentAlbum));
            OnPropertyChanged(nameof(HasCurrentAlbum));
            FetchLyricsCommand?.RaiseCanExecuteChanged();
            ReloadLyricsCommand?.RaiseCanExecuteChanged();
            PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Forces indexer bindings (PlaylistCovers[0..3]) to re-read the mutated array.</summary>
        internal void NotifyPlaylistCoversChanged()
        {
            OnPropertyChanged(nameof(PlaylistCovers));
            OnPropertyChanged("PlaylistCovers[]");
            OnPropertyChanged(nameof(HasPlaylistArtwork));
        }

        public RelayCommand<object?> NavigateCommand { get; }
        public RelayCommand ChooseMusicFolderCommand { get; }
        public RelayCommand RescanLibraryCommand { get; }
        public RelayCommand PlayPauseCommand { get; }
        public RelayCommand NextCommand { get; }
        public RelayCommand PreviousCommand { get; }
        public RelayCommand ToggleShuffleCommand { get; }
        public RelayCommand CycleRepeatCommand { get; }
        public RelayCommand ToggleMuteCommand { get; }
        public RelayCommand ToggleSortDirectionCommand { get; }
        public RelayCommand<SortField> SortByCommand { get; }
        public RelayCommand<Track?> PlayTrackCommand { get; }
        public RelayCommand<Track?> ToggleFavoriteCommand { get; }
        public RelayCommand<Track?> PlayNextCommand { get; }
        public RelayCommand<Track?> AddToQueueCommand { get; }
        public RelayCommand<Track?> RemoveFromQueueCommand { get; }
        public RelayCommand<Track?> MoveQueueUpCommand { get; }
        public RelayCommand<Track?> MoveQueueDownCommand { get; }
        public RelayCommand ClearQueueCommand { get; }
        public RelayCommand PlayAllDisplayedCommand { get; }
        public RelayCommand ShufflePlayDisplayedCommand { get; }
        public RelayCommand<AlbumGroup?> OpenAlbumCommand { get; }
        public RelayCommand<AlbumGroup?> PlayAlbumCommand { get; }
        public RelayCommand<AlbumGroup?> ShuffleAlbumCommand { get; }
        public RelayCommand<ArtistGroup?> OpenArtistCommand { get; }
        public RelayCommand<ArtistGroup?> PlayArtistCommand { get; }
        public RelayCommand<ArtistGroup?> ShuffleArtistCommand { get; }
        public RelayCommand<FolderGroup?> OpenFolderCommand { get; }
        public RelayCommand ClearGroupSelectionCommand { get; }
        public RelayCommand CreatePlaylistCommand { get; }
        public RelayCommand<Playlist?> RenamePlaylistCommand { get; }
        public RelayCommand<Playlist?> DeletePlaylistCommand { get; }
        public RelayCommand<Playlist?> PlayPlaylistCommand { get; }
        public RelayCommand<Track?> RemoveFromSelectedPlaylistCommand { get; }
        public RelayCommand<Track?> MovePlaylistTrackUpCommand { get; }
        public RelayCommand<Track?> MovePlaylistTrackDownCommand { get; }
        public RelayCommand<SleepTimerOption> SetSleepTimerCommand { get; }
        public RelayCommand ExportWrappedPngCommand { get; }
        public RelayCommand ToggleNowPlayingCommand { get; }
        public RelayCommand ClearSearchCommand { get; }
        public RelayCommand ToggleCurrentFavoriteCommand { get; }
        public RelayCommand<Track?> PlayQueueTrackCommand { get; }
        public RelayCommand ExitAppCommand { get; }
        public RelayCommand GoBackCommand { get; }
        public RelayCommand GoForwardCommand { get; }
        public RelayCommand ToggleQueueCommand { get; }
        public RelayCommand ToggleDetailPanelCommand { get; }
        public RelayCommand<LyricLine?> SeekToLyricCommand { get; }
        public RelayCommand FetchLyricsCommand { get; }
        public RelayCommand ReloadLyricsCommand { get; }
        public RelayCommand CacheLyricsCommand { get; }
        public RelayCommand AnalyzeLoudnessCommand { get; }
        public RelayCommand SearchDownloadsCommand { get; }
        public RelayCommand DownloadSelectedCommand { get; }
        public RelayCommand<DownloadResultItem?> DownloadResultCommand { get; }
        public RelayCommand CancelDownloadCommand { get; }
        public RelayCommand ChooseDownloadFolderCommand { get; }
        public RelayCommand OpenCookiesSetupCommand { get; }
        public RelayCommand<Playlist?> OpenPlaylistCommand { get; }
        public RelayCommand<string?> OpenArtistNamedCommand { get; }
        public RelayCommand<Track?> OpenAlbumNamedCommand { get; }
        public RelayCommand<ShelfItem?> OpenShelfItemCommand { get; }
        public RelayCommand<ShelfItem?> PlayShelfItemCommand { get; }
        public RelayCommand<ShelfItem?> ShuffleShelfItemCommand { get; }
        public RelayCommand<ArtistGroup?> ChooseArtistImageCommand { get; }
        public RelayCommand OpenWrappedStoriesCommand { get; }
        public RelayCommand<ArtistGroup?> ResetArtistImageCommand { get; }
        public RelayCommand ToggleLightModeCommand { get; }
        public RelayCommand<AppTheme> SelectThemeCommand { get; }


        public MainViewModel() : this(null) { }

        internal MainViewModel(string? dbPath)
        {
            _db = new DatabaseService(dbPath);
            _startupNotice = _db.RecoveryNotice
                ?? (_db.LastBackupError != null ? "The library backup could not be updated: " + _db.LastBackupError : null);
            _artwork = new ArtworkService(_db.ArtworkCacheDirectory);
            _scanner = new LibraryScannerService(_db, _artwork);
            _player = new AudioPlayerService();
            _queue = new QueueService();
            _lyricsService = new LyricsService();
            _sleepTimer = new SleepTimerService();
            _history = new ListeningHistoryService(_db);
            _wrappedService = new WrappedService(_db);

            _settings = _db.LoadSettings();
            ThemeService.Apply(_settings.Theme, _settings.IsLightMode);
            _volume = _settings.Volume;
            _isMuted = _settings.IsMuted;
            _isShuffle = _settings.IsShuffle;
            _repeatMode = _settings.RepeatMode;
            _sortField = _settings.SortField;
            _sortAscending = _settings.SortAscending;

            _player.Volume = _volume;
            _player.IsMuted = _isMuted;
            _queue.IsShuffle = _isShuffle;
            _queue.RepeatMode = _repeatMode;

            _player.TrackEnded += OnPlayerTrackEnded;
            _player.PlaybackError += OnPlayerError;
            _player.PlayStateChanged += OnPlayStateChanged;
            _scanner.LibraryChanged += OnLibraryFolderChanged;
            _sleepTimer.TimerExpired += OnSleepTimerExpired;
            _history.PlayRecorded += OnPlayRecorded;
            _history.SaveFailed += (_, ex) => ReportPersistenceError("play history", ex);

            NavigateCommand = new RelayCommand<object?>(NavigateTo);
            ChooseMusicFolderCommand = new RelayCommand(async () => await ChooseMusicFolderAsync());
            RescanLibraryCommand = new RelayCommand(async () => await RescanLibraryAsync());
            PlayPauseCommand = new RelayCommand(TogglePlayPause);
            NextCommand = new RelayCommand(() => SkipNext(isAutoAdvance: false));
            PreviousCommand = new RelayCommand(SkipPrevious);
            ToggleShuffleCommand = new RelayCommand(ToggleShuffle);
            CycleRepeatCommand = new RelayCommand(CycleRepeat);
            ToggleMuteCommand = new RelayCommand(ToggleMute);
            ToggleSortDirectionCommand = new RelayCommand(() => { SortAscending = !SortAscending; });
            SortByCommand = new RelayCommand<SortField>(SortBy);
            PlayTrackCommand = new RelayCommand<Track?>(PlayTrackFromContext);
            ToggleFavoriteCommand = new RelayCommand<Track?>(ToggleFavorite);
            PlayNextCommand = new RelayCommand<Track?>(PlayNextTrack);
            AddToQueueCommand = new RelayCommand<Track?>(AddTrackToQueue);
            RemoveFromQueueCommand = new RelayCommand<Track?>(RemoveTrackFromQueue);
            MoveQueueUpCommand = new RelayCommand<Track?>(MoveQueueItemUp);
            MoveQueueDownCommand = new RelayCommand<Track?>(MoveQueueItemDown);
            ClearQueueCommand = new RelayCommand(ClearQueue);
            PlayAllDisplayedCommand = new RelayCommand(() => PlayList(DisplayedTracks.ToList(), 0, shuffle: false));
            ShufflePlayDisplayedCommand = new RelayCommand(() => PlayList(DisplayedTracks.ToList(), 0, shuffle: true));
            OpenAlbumCommand = new RelayCommand<AlbumGroup?>(g =>
            {
                ClearSearchForNavigation();
                SelectedAlbum = g;
                CurrentPage = NavPage.Albums;
                RefreshDisplayedTracks();
                PushHistory();
            });
            PlayAlbumCommand = new RelayCommand<AlbumGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: false); });
            ShuffleAlbumCommand = new RelayCommand<AlbumGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: true); });
            OpenArtistCommand = new RelayCommand<ArtistGroup?>(g =>
            {
                ClearSearchForNavigation();
                SelectedArtist = g;
                CurrentPage = NavPage.Artists;
                RefreshDisplayedTracks();
                PushHistory();
            });
            PlayArtistCommand = new RelayCommand<ArtistGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: false); });
            ShuffleArtistCommand = new RelayCommand<ArtistGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: true); });
            OpenFolderCommand = new RelayCommand<FolderGroup?>(g =>
            {
                ClearSearchForNavigation();
                SelectedFolder = g;
                CurrentPage = NavPage.Folders;
                RefreshDisplayedTracks();
                PushHistory();
            });
            ClearGroupSelectionCommand = new RelayCommand(GoBackFromGroup);
            CreatePlaylistCommand = new RelayCommand(CreatePlaylist);
            RenamePlaylistCommand = new RelayCommand<Playlist?>(RenamePlaylist);
            DeletePlaylistCommand = new RelayCommand<Playlist?>(DeletePlaylist);
            PlayPlaylistCommand = new RelayCommand<Playlist?>(p =>
            {
                if (p == null) return;
                var tracks = WithEffectiveTags(_db.GetPlaylistTracks(p.Id));
                PlayList(tracks, 0, shuffle: false);
            });
            RemoveFromSelectedPlaylistCommand = new RelayCommand<Track?>(RemoveFromSelectedPlaylist);
            MovePlaylistTrackUpCommand = new RelayCommand<Track?>(t => MoveSelectedPlaylistTrack(t, -1));
            MovePlaylistTrackDownCommand = new RelayCommand<Track?>(t => MoveSelectedPlaylistTrack(t, +1));
            SetSleepTimerCommand = new RelayCommand<SleepTimerOption>(SetSleepTimer);
            ToggleLightModeCommand = new RelayCommand(() => IsLightMode = !IsLightMode);
            SelectThemeCommand = new RelayCommand<AppTheme>(theme => Theme = theme);
            ExportWrappedPngCommand = new RelayCommand(ExportWrappedPng, () => WrappedReport?.HasData == true);
            ToggleNowPlayingCommand = new RelayCommand(ToggleNowPlaying);
            ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);
            ToggleCurrentFavoriteCommand = new RelayCommand(() => ToggleFavorite(CurrentTrack));
            PlayQueueTrackCommand = new RelayCommand<Track?>(PlayFromQueue);
            ExitAppCommand = new RelayCommand(() => RequestPromptExit?.Invoke(this, EventArgs.Empty));
            GoBackCommand = new RelayCommand(GoBack);
            GoForwardCommand = new RelayCommand(GoForward);
            ToggleQueueCommand = new RelayCommand(() => IsQueueOpen = !IsQueueOpen);
            ToggleDetailPanelCommand = new RelayCommand(() => IsDetailPanelOpen = !IsDetailPanelOpen);
            SeekToLyricCommand = new RelayCommand<LyricLine?>(line =>
            {
                if (line != null && _player.HasLoadedTrack)
                {
                    SeekTo(line.Timestamp.TotalSeconds);
                    if (!IsPlaying)
                        Play();
                }
            });
            FetchLyricsCommand = new RelayCommand(() => _ = FetchLyricsOnlineAsync(),
                () => CurrentTrack != null && !HasLyrics && !IsFetchingLyrics);
            ReloadLyricsCommand = new RelayCommand(() => _ = FetchLyricsOnlineAsync(),
                () => CurrentTrack != null && !IsFetchingLyrics);
            CacheLyricsCommand = new RelayCommand(() => _ = CacheMissingLyricsAsync(), () => _lyricsCacheWindow == null);
            AnalyzeLoudnessCommand = new RelayCommand(() => _ = AnalyzeLoudnessAsync(), () => !IsAnalyzingLoudness);
            SearchDownloadsCommand = new RelayCommand(() => _ = SearchDownloadsAsync(), CanSearchDownloads);
            DownloadSelectedCommand = new RelayCommand(() => _ = DownloadSelectedAsync(),
                () => !IsDownloadWorking && SelectedDownloadResult != null);
            DownloadResultCommand = new RelayCommand<DownloadResultItem?>(item => _ = DownloadResultItemAsync(item),
                item => !IsDownloadWorking && item != null);
            CancelDownloadCommand = new RelayCommand(() =>
            {
                try { _downloadStop?.Cancel(); } catch { }
            }, () => IsDownloadWorking);
            ChooseDownloadFolderCommand = new RelayCommand(ChooseDownloadFolder, () => !IsDownloadWorking);
            OpenCookiesSetupCommand = new RelayCommand(OpenCookiesSetup, () => !IsDownloadWorking);
            RefreshYtDlpStatus();
            OpenPlaylistCommand = new RelayCommand<Playlist?>(p =>
            {
                if (p == null) return;
                ClearSearchForNavigation();
                SelectedPlaylist = p;
                CurrentPage = NavPage.Playlists;
                RefreshSelectedPlaylistTracks();
                PushHistory();
            });
            OpenArtistNamedCommand = new RelayCommand<string?>(name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                var key = name.Trim();
                // The name may be a whole tag with several singers; the first singer stands for it.
                var main = ArtistNames.Lead(key);
                var group = Artists.FirstOrDefault(a => a.Artist.Equals(key, StringComparison.OrdinalIgnoreCase) || a.Artist.Equals(main, StringComparison.OrdinalIgnoreCase))
                    ?? new ArtistGroup { Artist = main, Tracks = _allTracks.Where(t => ArtistNames.Split(t.Artist).Contains(main, StringComparer.OrdinalIgnoreCase)).ToList() };
                OpenArtistCommand.Execute(group);
            });
            OpenAlbumNamedCommand = new RelayCommand<Track?>(track =>
            {
                if (track == null || string.IsNullOrWhiteSpace(track.Album)) return;
                var albumName = track.Album.Trim();
                var artistName = ArtistNames.Lead(string.IsNullOrWhiteSpace(track.Artist) ? "Unknown Artist" : track.Artist);
                var group = Albums.FirstOrDefault(a => a.Album.Equals(albumName, StringComparison.OrdinalIgnoreCase)
                                                   && a.Artist.Equals(artistName, StringComparison.OrdinalIgnoreCase))
                    ?? Albums.FirstOrDefault(a => a.Album.Equals(albumName, StringComparison.OrdinalIgnoreCase)
                                                   && a.Tracks.Contains(track));
                if (group != null)
                    OpenAlbumCommand.Execute(group);
            });
            OpenWrappedStoriesCommand = new RelayCommand(OpenWrappedStories, () => WrappedReport?.HasData == true);
            ChooseArtistImageCommand = new RelayCommand<ArtistGroup?>(ChooseArtistImage);
            ResetArtistImageCommand = new RelayCommand<ArtistGroup?>(ResetArtistImage);
            PlayShelfItemCommand = new RelayCommand<ShelfItem?>(item =>
            {
                if (item?.Track != null) PlayList(new[] { item.Track }, 0, shuffle: false);
                else if (item?.Album != null) PlayList(item.Album.Tracks, 0, shuffle: false);
            });
            ShuffleShelfItemCommand = new RelayCommand<ShelfItem?>(item =>
            {
                if (item?.Album != null) PlayList(item.Album.Tracks, 0, shuffle: true);
                else if (item?.Track != null) PlayList(new[] { item.Track }, 0, shuffle: true);
            });
            OpenShelfItemCommand = new RelayCommand<ShelfItem?>(item =>
            {
                if (item == null)
                    return;

                // A song card plays that song; an album card opens the album page.
                if (item.Track != null)
                    PlayList(new[] { item.Track }, 0, shuffle: false);
                else if (item.Album != null)
                    OpenAlbumCommand.Execute(item.Album);
            });

            InitMetadataCommands();
            _volumeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _volumeSaveTimer.Tick += (_, _) =>
            {
                _volumeSaveTimer.Stop();
                SaveSettingsSafe();
            };

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();

            InitializeLibraryFromCache();
            PushHistory();
        }
        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                // Always notify: repeating the same message must still show the toast again.
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
        private static string CountText(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";

        public AppTheme Theme
        {
            get => _settings.Theme;
            set
            {
                if (_settings.Theme == value)
                    return;
                _settings.Theme = value;
                ThemeService.Apply(_settings.Theme, _settings.IsLightMode);
                OnPropertyChanged();
                SaveSettingsSafe();
            }
        }

        public bool IsLightMode
        {
            get => _settings.IsLightMode;
            set
            {
                if (_settings.IsLightMode == value)
                    return;
                _settings.IsLightMode = value;
                ThemeService.Apply(_settings.Theme, _settings.IsLightMode);
                OnPropertyChanged();
                SaveSettingsSafe();
            }
        }

        /// <summary>The last saved window placement; the bounds are null until the window has been positioned once.</summary>
        public (double? Left, double? Top, double? Width, double? Height, bool IsMaximized) WindowPlacement
            => (_settings.WindowLeft, _settings.WindowTop, _settings.WindowWidth, _settings.WindowHeight, _settings.WindowIsMaximized);

        public void SaveWindowPlacement(double left, double top, double width, double height, bool isMaximized)
        {
            if (_settings.WindowLeft == left && _settings.WindowTop == top
                && _settings.WindowWidth == width && _settings.WindowHeight == height
                && _settings.WindowIsMaximized == isMaximized)
                return;

            _settings.WindowLeft = left;
            _settings.WindowTop = top;
            _settings.WindowWidth = width;
            _settings.WindowHeight = height;
            _settings.WindowIsMaximized = isMaximized;
            SaveSettingsSafe();
        }
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try { _loudnessStop?.Cancel(); } catch { }
            try { _downloadStop?.Cancel(); } catch { }
            _uiTimer.Stop();
            _volumeSaveTimer.Stop();
            try { _db.SaveSettings(_settings); } catch (Exception ex) { ReportPersistenceError("settings", ex); }
            try { _history.Flush(); } catch (Exception ex) { ReportPersistenceError("play history", ex); }
            try { SaveQueueState(); } catch (Exception ex) { ReportPersistenceError("queue", ex); }
            try { _db.BackupIfStale(); } catch { }
            try { _db.Checkpoint(); } catch { }
            try { _scanner.Dispose(); } catch { }
            try { _player.Dispose(); } catch { }
        }

    }
}
