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
    public sealed class MainViewModel : ObservableObject, IDisposable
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

        private readonly List<Track> _allTracks = new List<Track>();
        private AppSettings _settings;

        private NavPage _currentPage = NavPage.AllTracks;
        private string _searchQuery = string.Empty;
        private SortField _sortField = SortField.Title;
        private bool _sortAscending = true;
        private string _statusMessage = string.Empty;
        private bool _isScanning;
        private bool _showFirstRunBanner;

        private Track? _currentTrack;
        private BitmapImage? _currentArtwork;
        private bool _isPlaying;
        private double _positionSeconds;
        private double _durationSeconds;
        private bool _isUserSeeking;
        private double _volume = 0.75;
        private bool _isMuted;
        private bool _isShuffle;
        private RepeatMode _repeatMode = RepeatMode.Off;

        private SleepTimerOption _sleepTimerOption = SleepTimerOption.Off;
        private string _sleepTimerStatus = string.Empty;

        private AlbumGroup? _selectedAlbum;
        private ArtistGroup? _selectedArtist;
        private FolderGroup? _selectedFolder;
        private Playlist? _selectedPlaylist;

        private int _activeLyricIndex = -1;
        private bool _hasLyrics;

        private WrappedRangeType _wrappedRangeType = WrappedRangeType.Month;
        private int _wrappedYear = DateTime.Now.Year;
        private int _wrappedMonth = DateTime.Now.Month;
        private WrappedReport? _wrappedReport;
        private int _savePositionCounter;

        public event EventHandler? PlaybackVisualStateChanged;
        public event EventHandler<int>? ActiveLyricChanged;
        public event EventHandler? RequestPromptExit;
        public event Func<string, string, string, string?>? RequestTextPrompt;

        public ObservableCollection<Track> DisplayedTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<AlbumGroup> Albums { get; } = new ObservableCollection<AlbumGroup>();
        public ObservableCollection<ArtistGroup> Artists { get; } = new ObservableCollection<ArtistGroup>();
        public ObservableCollection<FolderGroup> Folders { get; } = new ObservableCollection<FolderGroup>();
        public ObservableCollection<Playlist> Playlists { get; } = new ObservableCollection<Playlist>();
        public ObservableCollection<Track> PlaylistTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<Track> QueueTracks { get; } = new ObservableCollection<Track>();
        public ObservableCollection<LyricLine> Lyrics { get; } = new ObservableCollection<LyricLine>();
        public ObservableCollection<int> AvailableYears { get; } = new ObservableCollection<int>();

        public string[] MonthNames { get; } =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December"
        };

        public Array SortFields { get; } = Enum.GetValues(typeof(SortField));

        public SleepTimerOption[] SleepTimerOptions { get; } =
        {
            SleepTimerOption.Off,
            SleepTimerOption.Minutes15,
            SleepTimerOption.Minutes30,
            SleepTimerOption.Minutes45,
            SleepTimerOption.Minutes60,
            SleepTimerOption.EndOfTrack
        };

        #region Commands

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
        public RelayCommand<ArtistGroup?> OpenArtistCommand { get; }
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

        #endregion

        public MainViewModel()
        {
            _db = new DatabaseService();
            _artwork = new ArtworkService(_db.ArtworkCacheDirectory);
            _scanner = new LibraryScannerService(_db, _artwork);
            _player = new AudioPlayerService();
            _queue = new QueueService();
            _lyricsService = new LyricsService();
            _sleepTimer = new SleepTimerService();
            _history = new ListeningHistoryService(_db);
            _wrappedService = new WrappedService(_db);

            _settings = _db.LoadSettings();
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
            OpenAlbumCommand = new RelayCommand<AlbumGroup?>(g => { SelectedAlbum = g; RefreshDisplayedTracks(); });
            PlayAlbumCommand = new RelayCommand<AlbumGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: false); });
            OpenArtistCommand = new RelayCommand<ArtistGroup?>(g => { SelectedArtist = g; RefreshDisplayedTracks(); });
            OpenFolderCommand = new RelayCommand<FolderGroup?>(g => { SelectedFolder = g; RefreshDisplayedTracks(); });
            ClearGroupSelectionCommand = new RelayCommand(() =>
            {
                SelectedAlbum = null;
                SelectedArtist = null;
                SelectedFolder = null;
                RefreshDisplayedTracks();
            });
            CreatePlaylistCommand = new RelayCommand(CreatePlaylist);
            RenamePlaylistCommand = new RelayCommand<Playlist?>(RenamePlaylist);
            DeletePlaylistCommand = new RelayCommand<Playlist?>(DeletePlaylist);
            PlayPlaylistCommand = new RelayCommand<Playlist?>(p =>
            {
                if (p == null) return;
                var tracks = _db.GetPlaylistTracks(p.Id);
                PlayList(tracks, 0, shuffle: false);
            });
            RemoveFromSelectedPlaylistCommand = new RelayCommand<Track?>(RemoveFromSelectedPlaylist);
            MovePlaylistTrackUpCommand = new RelayCommand<Track?>(t => MoveSelectedPlaylistTrack(t, -1));
            MovePlaylistTrackDownCommand = new RelayCommand<Track?>(t => MoveSelectedPlaylistTrack(t, +1));
            SetSleepTimerCommand = new RelayCommand<SleepTimerOption>(SetSleepTimer);
            ExportWrappedPngCommand = new RelayCommand(ExportWrappedPng);
            ToggleNowPlayingCommand = new RelayCommand(() =>
            {
                CurrentPage = CurrentPage == NavPage.NowPlaying ? NavPage.AllTracks : NavPage.NowPlaying;
            });
            ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);
            ToggleCurrentFavoriteCommand = new RelayCommand(() => ToggleFavorite(CurrentTrack));
            PlayQueueTrackCommand = new RelayCommand<Track?>(PlayFromQueue);
            ExitAppCommand = new RelayCommand(() => RequestPromptExit?.Invoke(this, EventArgs.Empty));

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();

            InitializeLibraryFromCache();
        }

        #region Properties

        public NavPage CurrentPage
        {
            get => _currentPage;
            set
            {
                if (SetProperty(ref _currentPage, value))
                {
                    if (value == NavPage.Wrapped)
                        RefreshWrapped();
                    else if (value == NavPage.Playlists && SelectedPlaylist == null && Playlists.Count > 0)
                        SelectedPlaylist = Playlists[0];

                    RefreshDisplayedTracks();
                }
            }
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (SetProperty(ref _searchQuery, value))
                    RefreshDisplayedTracks();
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
                    _db.SaveSettings(_settings);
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
                    _db.SaveSettings(_settings);
                    OnPropertyChanged(nameof(SortDirectionGlyph));
                    RefreshDisplayedTracks();
                }
            }
        }

        public string SortDirectionGlyph => SortAscending ? "\uE74A" : "\uE74B";

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public bool IsScanning
        {
            get => _isScanning;
            set => SetProperty(ref _isScanning, value);
        }

        public bool ShowFirstRunBanner
        {
            get => _showFirstRunBanner;
            set => SetProperty(ref _showFirstRunBanner, value);
        }

        public string? MusicFolder
        {
            get => _settings.MusicFolder;
            set
            {
                if (_settings.MusicFolder != value)
                {
                    _settings.MusicFolder = value;
                    _db.SaveSettings(_settings);
                    OnPropertyChanged();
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
                    _db.SaveSettings(_settings);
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
                    _db.SaveSettings(_settings);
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
                    _db.SaveSettings(_settings);
                    _scanner.ConfigureWatcher(_settings.MusicFolder, value);
                    OnPropertyChanged();
                }
            }
        }

        public Track? CurrentTrack
        {
            get => _currentTrack;
            private set
            {
                if (SetProperty(ref _currentTrack, value))
                {
                    OnPropertyChanged(nameof(HasCurrentTrack));
                    OnPropertyChanged(nameof(CurrentTitle));
                    OnPropertyChanged(nameof(CurrentArtist));
                    OnPropertyChanged(nameof(CurrentAlbum));
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public bool HasCurrentTrack => CurrentTrack != null;
        public string CurrentTitle => CurrentTrack?.Title ?? "Nothing playing";
        public string CurrentArtist => CurrentTrack?.Artist ?? "Choose a track to begin";
        public string CurrentAlbum => CurrentTrack?.Album ?? string.Empty;

        public BitmapImage? CurrentArtwork
        {
            get => _currentArtwork;
            private set => SetProperty(ref _currentArtwork, value);
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            private set
            {
                if (SetProperty(ref _isPlaying, value))
                {
                    OnPropertyChanged(nameof(PlayPauseGlyph));
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public string PlayPauseGlyph => IsPlaying ? "\uE769" : "\uE768";

        public double PositionSeconds
        {
            get => _positionSeconds;
            set
            {
                if (SetProperty(ref _positionSeconds, value) && _isUserSeeking)
                {
                    OnPropertyChanged(nameof(PositionText));
                }
            }
        }

        public double DurationSeconds
        {
            get => _durationSeconds;
            private set
            {
                if (SetProperty(ref _durationSeconds, value))
                {
                    OnPropertyChanged(nameof(DurationText));
                }
            }
        }

        public string PositionText => FormatSeconds(PositionSeconds);
        public string DurationText => FormatSeconds(DurationSeconds);

        public double Volume
        {
            get => _volume;
            set
            {
                var clamped = Math.Clamp(value, 0, 1);
                if (SetProperty(ref _volume, clamped))
                {
                    _player.Volume = clamped;
                    if (clamped > 0 && _isMuted)
                    {
                        _isMuted = false;
                        _player.IsMuted = false;
                        OnPropertyChanged(nameof(IsMuted));
                        OnPropertyChanged(nameof(VolumeGlyph));
                    }
                    _settings.Volume = clamped;
                    _settings.IsMuted = _isMuted;
                    _db.SaveSettings(_settings);
                    OnPropertyChanged(nameof(VolumeGlyph));
                }
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (SetProperty(ref _isMuted, value))
                {
                    _player.IsMuted = value;
                    _settings.IsMuted = value;
                    _db.SaveSettings(_settings);
                    OnPropertyChanged(nameof(VolumeGlyph));
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public string VolumeGlyph
        {
            get
            {
                if (IsMuted || Volume <= 0.001) return "\uE74F";
                if (Volume < 0.35) return "\uE993";
                if (Volume < 0.7) return "\uE994";
                return "\uE767";
            }
        }

        public bool IsShuffle
        {
            get => _isShuffle;
            set
            {
                if (SetProperty(ref _isShuffle, value))
                {
                    _queue.IsShuffle = value;
                    _settings.IsShuffle = value;
                    _db.SaveSettings(_settings);
                }
            }
        }

        public RepeatMode RepeatMode
        {
            get => _repeatMode;
            set
            {
                if (SetProperty(ref _repeatMode, value))
                {
                    _queue.RepeatMode = value;
                    _settings.RepeatMode = value;
                    _db.SaveSettings(_settings);
                    OnPropertyChanged(nameof(RepeatLabel));
                }
            }
        }

        public string RepeatLabel => RepeatMode switch
        {
            RepeatMode.All => "All",
            RepeatMode.One => "1",
            _ => "Off"
        };

        public SleepTimerOption SleepTimerOption
        {
            get => _sleepTimerOption;
            set => SetProperty(ref _sleepTimerOption, value);
        }

        public string SleepTimerStatus
        {
            get => _sleepTimerStatus;
            private set => SetProperty(ref _sleepTimerStatus, value);
        }

        public AlbumGroup? SelectedAlbum
        {
            get => _selectedAlbum;
            set
            {
                if (SetProperty(ref _selectedAlbum, value))
                    OnPropertyChanged(nameof(HasGroupSelection));
            }
        }

        public ArtistGroup? SelectedArtist
        {
            get => _selectedArtist;
            set
            {
                if (SetProperty(ref _selectedArtist, value))
                    OnPropertyChanged(nameof(HasGroupSelection));
            }
        }

        public FolderGroup? SelectedFolder
        {
            get => _selectedFolder;
            set
            {
                if (SetProperty(ref _selectedFolder, value))
                    OnPropertyChanged(nameof(HasGroupSelection));
            }
        }

        public bool HasGroupSelection => SelectedAlbum != null || SelectedArtist != null || SelectedFolder != null;

        public Playlist? SelectedPlaylist
        {
            get => _selectedPlaylist;
            set
            {
                if (SetProperty(ref _selectedPlaylist, value))
                    RefreshSelectedPlaylistTracks();
            }
        }

        public bool HasLyrics
        {
            get => _hasLyrics;
            private set => SetProperty(ref _hasLyrics, value);
        }

        public int ActiveLyricIndex
        {
            get => _activeLyricIndex;
            private set => SetProperty(ref _activeLyricIndex, value);
        }

        public WrappedRangeType WrappedRangeType
        {
            get => _wrappedRangeType;
            set
            {
                if (SetProperty(ref _wrappedRangeType, value))
                {
                    OnPropertyChanged(nameof(IsWrappedMonth));
                    RefreshWrapped();
                }
            }
        }

        public bool IsWrappedMonth => WrappedRangeType == WrappedRangeType.Month;

        public int WrappedYear
        {
            get => _wrappedYear;
            set
            {
                if (SetProperty(ref _wrappedYear, value))
                    RefreshWrapped();
            }
        }

        public int WrappedMonthIndex
        {
            get => Math.Clamp(_wrappedMonth - 1, 0, 11);
            set
            {
                var m = Math.Clamp(value + 1, 1, 12);
                if (_wrappedMonth != m)
                {
                    _wrappedMonth = m;
                    OnPropertyChanged();
                    RefreshWrapped();
                }
            }
        }

        public WrappedReport? WrappedReport
        {
            get => _wrappedReport;
            private set => SetProperty(ref _wrappedReport, value);
        }

        public int LibraryTrackCount => _allTracks.Count;

        public string PageTitle => CurrentPage switch
        {
            NavPage.AllTracks => "Library",
            NavPage.Albums => SelectedAlbum != null ? SelectedAlbum.Album : "Albums",
            NavPage.Artists => SelectedArtist != null ? SelectedArtist.Artist : "Artists",
            NavPage.Folders => SelectedFolder != null ? SelectedFolder.DisplayName : "Folders",
            NavPage.Favorites => "Favorites",
            NavPage.Playlists => SelectedPlaylist != null ? SelectedPlaylist.Name : "Playlists",
            NavPage.Queue => "Up Next",
            NavPage.Wrapped => "Wrapped",
            NavPage.Settings => "Settings",
            NavPage.NowPlaying => "Now Playing",
            _ => "Library"
        };

        public string LibrarySummaryText =>
            _allTracks.Count == 1 ? "1 track indexed" : $"{_allTracks.Count} tracks indexed";

        #endregion

        #region Initialization & Library Scanning

        private void InitializeLibraryFromCache()
        {
            ReloadFromDatabase();
            RefreshPlaylists();
            RestoreQueueState();

            if (string.IsNullOrWhiteSpace(_settings.MusicFolder) || !Directory.Exists(_settings.MusicFolder))
            {
                ShowFirstRunBanner = true;
                StatusMessage = "Choose a local music folder to get started.";
            }
            else
            {
                ShowFirstRunBanner = false;
                _scanner.ConfigureWatcher(_settings.MusicFolder, _settings.WatchFolderChanges);
                StatusMessage = _allTracks.Count > 0
                    ? LibrarySummaryText
                    : "Ready to scan your music folder.";
            }

            RefreshWrappedYears();
            RefreshWrapped();
        }

        private void ReloadFromDatabase()
        {
            _allTracks.Clear();
            var tracks = _db.GetAllTracks();
            foreach (var t in tracks)
            {
                if (!string.IsNullOrEmpty(t.ArtworkPath))
                    t.Thumbnail = _artwork.LoadImage(t.ArtworkPath, 96);
                _allTracks.Add(t);
            }

            RebuildGroups();
            RefreshDisplayedTracks();
            OnPropertyChanged(nameof(LibraryTrackCount));
            OnPropertyChanged(nameof(LibrarySummaryText));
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
                    CoverImage = _artwork.LoadImage(artPath, 260),
                    Tracks = list
                });
            }

            Artists.Clear();
            foreach (var g in _allTracks
                .GroupBy(t => string.IsNullOrWhiteSpace(t.Artist) ? "Unknown Artist" : t.Artist, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var list = g.OrderBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(t => t.TrackNumber)
                            .ToList();
                Artists.Add(new ArtistGroup
                {
                    Artist = g.Key,
                    Tracks = list,
                    AlbumCount = list.Select(t => t.Album).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                });
            }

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
                MusicFolder = dialog.FolderName;
                ShowFirstRunBanner = false;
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
                var (added, updated, removed) = await _scanner.ScanFolderAsync(MusicFolder);
                ReloadFromDatabase();
                RefreshPlaylists();
                StatusMessage = $"Scan complete · {added} added, {updated} updated, {removed} removed";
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
            Application.Current?.Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (!IsScanning && !string.IsNullOrWhiteSpace(MusicFolder))
                    await RescanLibraryAsync();
            }));
        }

        #endregion

        #region Browsing, Search & Sort

        private void NavigateTo(object? param)
        {
            if (param is NavPage page)
            {
                SelectedAlbum = null;
                SelectedArtist = null;
                SelectedFolder = null;
                CurrentPage = page;
                OnPropertyChanged(nameof(PageTitle));
            }
            else if (param is string str && Enum.TryParse<NavPage>(str, true, out var parsed))
            {
                SelectedAlbum = null;
                SelectedArtist = null;
                SelectedFolder = null;
                CurrentPage = parsed;
                OnPropertyChanged(nameof(PageTitle));
            }
        }

        private void RefreshDisplayedTracks()
        {
            IEnumerable<Track> source;
            switch (CurrentPage)
            {
                case NavPage.Favorites:
                    source = _allTracks.Where(t => t.IsFavorite);
                    break;
                case NavPage.Albums when SelectedAlbum != null:
                    source = SelectedAlbum.Tracks;
                    break;
                case NavPage.Artists when SelectedArtist != null:
                    source = SelectedArtist.Tracks;
                    break;
                case NavPage.Folders when SelectedFolder != null:
                    source = SelectedFolder.Tracks;
                    break;
                default:
                    source = _allTracks;
                    break;
            }

            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                var q = SearchQuery.Trim();
                source = source.Where(t =>
                    t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Album.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));
            }

            source = ApplySort(source);

            DisplayedTracks.Clear();
            foreach (var t in source)
                DisplayedTracks.Add(t);

            OnPropertyChanged(nameof(PageTitle));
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

        #endregion

        #region Playback & Queue

        private void PlayTrackFromContext(Track? track)
        {
            if (track == null) return;
            var context = CurrentPage == NavPage.Playlists && SelectedPlaylist != null
                ? PlaylistTracks.ToList()
                : DisplayedTracks.ToList();

            var index = context.FindIndex(t => t.Id == track.Id);
            if (index < 0)
            {
                context = new List<Track> { track };
                index = 0;
            }

            PlayList(context, index, shuffle: false);
        }

        public void PlayList(IReadOnlyList<Track> tracks, int startIndex, bool shuffle)
        {
            if (tracks.Count == 0) return;

            if (shuffle)
            {
                IsShuffle = true;
                var rng = new Random();
                startIndex = rng.Next(tracks.Count);
            }

            _queue.SetQueue(tracks, startIndex);
            SyncQueueObservable();

            var target = _queue.CurrentTrack;
            if (target != null)
                LoadAndPlay(target, 0, autoPlay: true);
        }

        private void PlayFromQueue(Track? track)
        {
            if (track == null) return;
            var idx = QueueTracks.IndexOf(track);
            if (idx < 0) return;
            var target = _queue.SelectIndex(idx);
            if (target != null)
                LoadAndPlay(target, 0, autoPlay: true);
        }

        private void LoadAndPlay(Track track, double initialPosition, bool autoPlay)
        {
            MarkPlayingTrack(track);
            CurrentTrack = track;
            CurrentArtwork = _artwork.LoadImage(track.ArtworkPath, 600);
            PositionSeconds = initialPosition;
            DurationSeconds = track.DurationSeconds;

            LoadLyrics(track);

            bool ok = _player.Load(track.FilePath, initialPosition, autoPlay);
            if (ok)
            {
                var actualDuration = _player.DurationSeconds;
                if (actualDuration > 0)
                    DurationSeconds = actualDuration;

                if (autoPlay)
                    _history.BeginTrack(track);
            }

            SaveQueueState();
        }

        private void MarkPlayingTrack(Track? active)
        {
            foreach (var t in _allTracks)
                t.IsPlaying = active != null && t.FilePath.Equals(active.FilePath, StringComparison.OrdinalIgnoreCase);
            foreach (var t in QueueTracks)
                t.IsPlaying = active != null && t.FilePath.Equals(active.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        public void TogglePlayPause()
        {
            if (!_player.HasLoadedTrack)
            {
                if (_queue.CurrentTrack != null)
                    LoadAndPlay(_queue.CurrentTrack, PositionSeconds, autoPlay: true);
                else if (DisplayedTracks.Count > 0)
                    PlayList(DisplayedTracks.ToList(), 0, shuffle: false);
                return;
            }

            if (_player.IsPlaying)
            {
                _player.Pause();
                _history.NotifyPaused();
            }
            else
            {
                _player.Play();
                if (CurrentTrack != null)
                    _history.BeginTrack(CurrentTrack);
            }
        }

        public void Play()
        {
            if (!_player.HasLoadedTrack)
                TogglePlayPause();
            else
                _player.Play();
        }

        public void Pause()
        {
            if (_player.IsPlaying)
            {
                _player.Pause();
                _history.NotifyPaused();
            }
        }

        public void StopPlayback()
        {
            _history.Flush();
            _player.Stop();
            PositionSeconds = 0;
        }

        public void SkipNext(bool isAutoAdvance)
        {
            if (isAutoAdvance && _sleepTimer.ConsumeEndOfTrack())
            {
                SleepTimerOption = SleepTimerOption.Off;
                SleepTimerStatus = string.Empty;
                StopPlayback();
                StatusMessage = "Sleep timer ended playback.";
                return;
            }

            _history.Flush();
            var next = _queue.Next(isAutoAdvance);
            if (next != null)
            {
                LoadAndPlay(next, 0, autoPlay: true);
            }
            else
            {
                _player.Stop();
                PositionSeconds = 0;
            }
        }

        public void SkipPrevious()
        {
            if (PositionSeconds > 3.5 && _player.HasLoadedTrack)
            {
                SeekTo(0);
                return;
            }

            _history.Flush();
            var prev = _queue.Previous();
            if (prev != null)
                LoadAndPlay(prev, 0, autoPlay: true);
        }

        public void BeginUserSeek() => _isUserSeeking = true;

        public void EndUserSeek(double targetSeconds)
        {
            _isUserSeeking = false;
            SeekTo(targetSeconds);
        }

        public void SeekBy(double deltaSeconds)
        {
            if (!_player.HasLoadedTrack) return;
            SeekTo(Math.Clamp(PositionSeconds + deltaSeconds, 0, DurationSeconds));
        }

        public void SeekTo(double seconds)
        {
            if (!_player.HasLoadedTrack) return;
            _history.NotifySeeked();
            _player.Seek(seconds);
            PositionSeconds = seconds;
            OnPropertyChanged(nameof(PositionText));
            UpdateActiveLyric(seconds);
        }

        public void ToggleShuffle() => IsShuffle = !IsShuffle;

        public void CycleRepeat()
        {
            RepeatMode = RepeatMode switch
            {
                RepeatMode.Off => RepeatMode.All,
                RepeatMode.All => RepeatMode.One,
                _ => RepeatMode.Off
            };
        }

        public void ToggleMute() => IsMuted = !IsMuted;

        private void PlayNextTrack(Track? track)
        {
            if (track == null) return;
            _queue.PlayNext(track);
            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = $"Queued next: {track.Title}";
        }

        private void AddTrackToQueue(Track? track)
        {
            if (track == null) return;
            _queue.AddToEnd(track);
            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = $"Added to queue: {track.Title}";
        }

        private void RemoveTrackFromQueue(Track? track)
        {
            if (track == null) return;
            var idx = QueueTracks.IndexOf(track);
            if (idx < 0) return;

            bool removedCurrent = _queue.RemoveAt(idx);
            SyncQueueObservable();
            if (removedCurrent)
            {
                _history.Flush();
                if (_queue.CurrentTrack != null)
                    LoadAndPlay(_queue.CurrentTrack, 0, autoPlay: IsPlaying);
                else
                {
                    _player.Stop();
                    CurrentTrack = null;
                    CurrentArtwork = null;
                    PositionSeconds = 0;
                    DurationSeconds = 0;
                }
            }
            SaveQueueState();
        }

        private void MoveQueueItemUp(Track? track)
        {
            if (track == null) return;
            var idx = QueueTracks.IndexOf(track);
            if (idx > 0)
            {
                _queue.MoveItem(idx, idx - 1);
                SyncQueueObservable();
                SaveQueueState();
            }
        }

        private void MoveQueueItemDown(Track? track)
        {
            if (track == null) return;
            var idx = QueueTracks.IndexOf(track);
            if (idx >= 0 && idx + 1 < QueueTracks.Count)
            {
                _queue.MoveItem(idx, idx + 1);
                SyncQueueObservable();
                SaveQueueState();
            }
        }

        private void ClearQueue()
        {
            _history.Flush();
            _player.Stop();
            _queue.Clear();
            SyncQueueObservable();
            CurrentTrack = null;
            CurrentArtwork = null;
            PositionSeconds = 0;
            DurationSeconds = 0;
            Lyrics.Clear();
            HasLyrics = false;
            SaveQueueState();
        }

        private void SyncQueueObservable()
        {
            QueueTracks.Clear();
            foreach (var t in _queue.Items)
                QueueTracks.Add(t);
        }

        private void RestoreQueueState()
        {
            var state = _db.LoadQueueState();
            if (state.TrackPaths.Count == 0) return;

            var byPath = _allTracks.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
            var restored = new List<Track>();
            foreach (var path in state.TrackPaths)
            {
                if (byPath.TryGetValue(path, out var t))
                    restored.Add(t);
            }

            if (restored.Count == 0) return;
            var idx = Math.Clamp(state.CurrentIndex, 0, restored.Count - 1);
            _queue.SetQueue(restored, idx);
            SyncQueueObservable();

            var track = _queue.CurrentTrack;
            if (track != null)
            {
                MarkPlayingTrack(track);
                CurrentTrack = track;
                CurrentArtwork = _artwork.LoadImage(track.ArtworkPath, 600);
                PositionSeconds = state.PositionSeconds;
                DurationSeconds = track.DurationSeconds;
                LoadLyrics(track);
                _player.Load(track.FilePath, state.PositionSeconds, autoPlay: false);
            }
        }

        public void SaveQueueState()
        {
            _db.SaveQueueState(_queue.GetTrackPaths(), _queue.CurrentIndex, PositionSeconds);
        }

        #endregion

        #region Favorites & Playlists

        private void ToggleFavorite(Track? track)
        {
            if (track == null) return;
            track.IsFavorite = !track.IsFavorite;
            _db.SetFavorite(track.Id, track.IsFavorite);
            if (CurrentPage == NavPage.Favorites)
                RefreshDisplayedTracks();
        }

        private void RefreshPlaylists()
        {
            var keepId = SelectedPlaylist?.Id;
            Playlists.Clear();
            foreach (var p in _db.GetPlaylists())
                Playlists.Add(p);

            if (keepId.HasValue)
                SelectedPlaylist = Playlists.FirstOrDefault(p => p.Id == keepId.Value);
            else if (Playlists.Count > 0 && SelectedPlaylist == null)
                SelectedPlaylist = Playlists[0];
        }

        private void RefreshSelectedPlaylistTracks()
        {
            PlaylistTracks.Clear();
            if (SelectedPlaylist == null) return;

            var tracks = _db.GetPlaylistTracks(SelectedPlaylist.Id);
            foreach (var t in tracks)
            {
                var live = _allTracks.FirstOrDefault(a => a.Id == t.Id);
                PlaylistTracks.Add(live ?? t);
            }
            SelectedPlaylist.TrackCount = PlaylistTracks.Count;
        }

        private void CreatePlaylist()
        {
            var name = RequestTextPrompt?.Invoke("New Playlist", "Playlist name:", "My Playlist");
            if (string.IsNullOrWhiteSpace(name)) return;

            var created = _db.CreatePlaylist(name.Trim());
            Playlists.Add(created);
            SelectedPlaylist = created;
            StatusMessage = $"Created playlist \"{created.Name}\".";
        }

        private void RenamePlaylist(Playlist? playlist)
        {
            if (playlist == null) return;
            var name = RequestTextPrompt?.Invoke("Rename Playlist", "New name:", playlist.Name);
            if (string.IsNullOrWhiteSpace(name)) return;

            _db.RenamePlaylist(playlist.Id, name.Trim());
            playlist.Name = name.Trim();
            OnPropertyChanged(nameof(PageTitle));
        }

        private void DeletePlaylist(Playlist? playlist)
        {
            if (playlist == null) return;
            _db.DeletePlaylist(playlist.Id);
            Playlists.Remove(playlist);
            SelectedPlaylist = Playlists.FirstOrDefault();
            RefreshSelectedPlaylistTracks();
        }

        public void AddTrackToPlaylist(Playlist playlist, Track track)
        {
            _db.AddTrackToPlaylist(playlist.Id, track.Id);
            playlist.TrackCount = _db.GetPlaylistTracks(playlist.Id).Count;
            if (SelectedPlaylist?.Id == playlist.Id)
                RefreshSelectedPlaylistTracks();
            StatusMessage = $"Added \"{track.Title}\" to {playlist.Name}";
        }

        private void RemoveFromSelectedPlaylist(Track? track)
        {
            if (track == null || SelectedPlaylist == null) return;
            _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, track.Id);
            RefreshSelectedPlaylistTracks();
        }

        private void MoveSelectedPlaylistTrack(Track? track, int delta)
        {
            if (track == null || SelectedPlaylist == null) return;
            var idx = PlaylistTracks.IndexOf(track);
            var target = idx + delta;
            if (idx < 0 || target < 0 || target >= PlaylistTracks.Count) return;

            PlaylistTracks.Move(idx, target);
            _db.ReplacePlaylistOrder(SelectedPlaylist.Id, PlaylistTracks.Select(t => t.Id).ToList());
        }

        #endregion

        #region Lyrics, Sleep Timer & Wrapped

        private void LoadLyrics(Track track)
        {
            Lyrics.Clear();
            ActiveLyricIndex = -1;
            var parsed = _lyricsService.LoadLyricsForTrack(track.FilePath);
            foreach (var line in parsed)
                Lyrics.Add(line);
            HasLyrics = Lyrics.Count > 0;
        }

        private void UpdateActiveLyric(double positionSeconds)
        {
            if (!HasLyrics) return;
            var idx = _lyricsService.FindActiveLineIndex(Lyrics, positionSeconds);
            if (idx == ActiveLyricIndex) return;

            if (ActiveLyricIndex >= 0 && ActiveLyricIndex < Lyrics.Count)
                Lyrics[ActiveLyricIndex].IsActive = false;
            if (idx >= 0 && idx < Lyrics.Count)
                Lyrics[idx].IsActive = true;

            ActiveLyricIndex = idx;
            ActiveLyricChanged?.Invoke(this, idx);
        }

        private void SetSleepTimer(SleepTimerOption option)
        {
            _sleepTimer.Set(option);
            SleepTimerOption = option;
            SleepTimerStatus = _sleepTimer.StatusLabel;
        }

        private void OnSleepTimerExpired(object? sender, EventArgs e)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                SleepTimerOption = SleepTimerOption.Off;
                SleepTimerStatus = string.Empty;
                Pause();
                StatusMessage = "Sleep timer paused playback.";
            }));
        }

        private void RefreshWrappedYears()
        {
            AvailableYears.Clear();
            foreach (var y in _wrappedService.GetAvailableYears())
                AvailableYears.Add(y);
            if (!AvailableYears.Contains(_wrappedYear) && AvailableYears.Count > 0)
                _wrappedYear = AvailableYears[0];
        }

        public void RefreshWrapped()
        {
            WrappedReport = _wrappedService.BuildReport(_wrappedRangeType, _wrappedYear, _wrappedMonth);
        }

        private void ExportWrappedPng()
        {
            if (WrappedReport == null || !WrappedReport.HasData)
            {
                StatusMessage = "Listen to a few tracks before exporting Wrapped.";
                return;
            }

            var safeLabel = WrappedReport.PeriodLabel.Replace(" ", "-").ToLowerInvariant();
            var dialog = new SaveFileDialog
            {
                Title = "Export Wrapped summary card",
                Filter = "PNG Image (*.png)|*.png",
                FileName = $"needle-wrapped-{safeLabel}.png"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    WrappedExportService.ExportToPng(WrappedReport, dialog.FileName);
                    StatusMessage = $"Exported Wrapped card to {Path.GetFileName(dialog.FileName)}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Export failed: {ex.Message}";
                }
            }
        }

        #endregion

        #region Timer & Player Events

        private void OnUiTimerTick(object? sender, EventArgs e)
        {
            _sleepTimer.Tick();
            if (_sleepTimer.IsActive)
                SleepTimerStatus = _sleepTimer.StatusLabel;
            else if (!string.IsNullOrEmpty(SleepTimerStatus))
                SleepTimerStatus = string.Empty;

            if (_player.HasLoadedTrack && _player.IsPlaying)
            {
                _history.OnPlaybackTick(true);
                if (!_isUserSeeking)
                {
                    var pos = _player.PositionSeconds;
                    PositionSeconds = pos;
                    OnPropertyChanged(nameof(PositionText));
                    UpdateActiveLyric(pos);
                }

                _savePositionCounter++;
                if (_savePositionCounter >= 20)
                {
                    _savePositionCounter = 0;
                    SaveQueueState();
                }
            }
            else
            {
                _history.OnPlaybackTick(false);
            }
        }

        private void OnPlayerTrackEnded(object? sender, EventArgs e)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                SkipNext(isAutoAdvance: true);
            }));
        }

        private void OnPlayerError(object? sender, string message)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusMessage = message;
            }));
        }

        private void OnPlayStateChanged(object? sender, bool isPlaying)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                IsPlaying = isPlaying;
            }));
        }

        private void OnPlayRecorded(object? sender, Track track)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                var live = _allTracks.FirstOrDefault(t => t.FilePath.Equals(track.FilePath, StringComparison.OrdinalIgnoreCase));
                if (live != null) live.PlayCount++;
                RefreshWrappedYears();
                if (CurrentPage == NavPage.Wrapped)
                    RefreshWrapped();
            }));
        }

        #endregion

        private static string FormatSeconds(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                seconds = 0;
            var ts = TimeSpan.FromSeconds(seconds);
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }

        public void Dispose()
        {
            _uiTimer.Stop();
            _history.Flush();
            SaveQueueState();
            _scanner.Dispose();
            _player.Dispose();
        }
    }
}
