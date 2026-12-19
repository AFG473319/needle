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
        private readonly DispatcherTimer _volumeSaveTimer;

        private readonly List<Track> _allTracks = new List<Track>();
        private AppSettings _settings;

        private NavPage _currentPage = NavPage.Home;
        private NavPage _pageBeforeNowPlaying = NavPage.Home;
        private bool _isQueueOpen;
        private string _searchQuery = string.Empty;
        private SortField _sortField = SortField.Title;
        private bool _sortAscending = true;
        private string _statusMessage = string.Empty;
        private bool _isScanning;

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
        public ObservableCollection<ShelfItem> RecentlyPlayed { get; } = new ObservableCollection<ShelfItem>();
        public ObservableCollection<ShelfItem> RecentlyAdded { get; } = new ObservableCollection<ShelfItem>();

        /// <summary>Always four slots; used for the 2x2 cover mosaic of a playlist.</summary>
        public BitmapImage?[] PlaylistCovers { get; } = new BitmapImage?[4];

        public string[] MonthNames { get; } =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December"
        };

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
        public RelayCommand GoBackCommand { get; }
        public RelayCommand ToggleQueueCommand { get; }
        public RelayCommand<LyricLine?> SeekToLyricCommand { get; }
        public RelayCommand<Playlist?> OpenPlaylistCommand { get; }
        public RelayCommand<string?> OpenArtistNamedCommand { get; }
        public RelayCommand<ShelfItem?> OpenShelfItemCommand { get; }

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
            OpenAlbumCommand = new RelayCommand<AlbumGroup?>(g =>
            {
                SelectedAlbum = g;
                CurrentPage = NavPage.Albums;
                RefreshDisplayedTracks();
            });
            PlayAlbumCommand = new RelayCommand<AlbumGroup?>(g => { if (g != null) PlayList(g.Tracks, 0, shuffle: false); });
            OpenArtistCommand = new RelayCommand<ArtistGroup?>(g =>
            {
                SelectedArtist = g;
                CurrentPage = NavPage.Artists;
                RefreshDisplayedTracks();
            });
            OpenFolderCommand = new RelayCommand<FolderGroup?>(g =>
            {
                SelectedFolder = g;
                CurrentPage = NavPage.Folders;
                RefreshDisplayedTracks();
            });
            ClearGroupSelectionCommand = new RelayCommand(GoBackFromGroup);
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
            ToggleNowPlayingCommand = new RelayCommand(ToggleNowPlaying);
            ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);
            ToggleCurrentFavoriteCommand = new RelayCommand(() => ToggleFavorite(CurrentTrack));
            PlayQueueTrackCommand = new RelayCommand<Track?>(PlayFromQueue);
            ExitAppCommand = new RelayCommand(() => RequestPromptExit?.Invoke(this, EventArgs.Empty));
            GoBackCommand = new RelayCommand(GoBack);
            ToggleQueueCommand = new RelayCommand(() => IsQueueOpen = !IsQueueOpen);
            SeekToLyricCommand = new RelayCommand<LyricLine?>(line =>
            {
                if (line != null && _player.HasLoadedTrack)
                {
                    SeekTo(line.Timestamp.TotalSeconds);
                    if (!IsPlaying)
                        Play();
                }
            });
            OpenPlaylistCommand = new RelayCommand<Playlist?>(p =>
            {
                if (p == null) return;
                SelectedPlaylist = p;
                CurrentPage = NavPage.Playlists;
            });
            OpenArtistNamedCommand = new RelayCommand<string?>(name =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                var key = name.Trim();
                var group = Artists.FirstOrDefault(a => a.Artist.Equals(key, StringComparison.OrdinalIgnoreCase))
                    ?? new ArtistGroup { Artist = key, Tracks = _allTracks.Where(t => t.Artist.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList() };
                OpenArtistCommand.Execute(group);
            });
            OpenShelfItemCommand = new RelayCommand<ShelfItem?>(item =>
            {
                if (item == null)
                    return;

                // A card that remembers a track resumes it; an album card opens the album.
                if (item.Track != null)
                {
                    var neighbours = RecentlyPlayed.Where(s => s.Track != null).Select(s => s.Track!).ToList();
                    var index = neighbours.FindIndex(t => t.Id == item.Track.Id);
                    if (index >= 0)
                        PlayList(neighbours, index, shuffle: false);
                }
                else if (item.Album != null)
                {
                    OpenAlbumCommand.Execute(item.Album);
                }
            });

            _volumeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _volumeSaveTimer.Tick += (_, _) =>
            {
                _volumeSaveTimer.Stop();
                _db.SaveSettings(_settings);
            };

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
                    if (value != NavPage.NowPlaying)
                        _pageBeforeNowPlaying = value;

                    if (value == NavPage.Wrapped)
                        RefreshWrapped();
                    else if (value == NavPage.Home)
                        RefreshHome();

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
                {
                    OnPropertyChanged(nameof(IsSearching));
                    RefreshDisplayedTracks();
                }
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
                    RefreshDisplayedTracks();
                }
            }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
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
                    _db.SaveSettings(_settings);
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
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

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
                    }
                    _settings.Volume = clamped;
                    _settings.IsMuted = _isMuted;
                    ScheduleVolumeSave();
                    OnPropertyChanged(nameof(VolumeKind));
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
                    ScheduleVolumeSave();
                    OnPropertyChanged(nameof(VolumeKind));
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        /// <summary>"Mute", "Low" or "High": names the volume glyph shown in the player bar.</summary>
        public string VolumeKind
        {
            get
            {
                if (IsMuted || Volume <= 0.001) return "Mute";
                return Volume < 0.45 ? "Low" : "High";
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
                }
            }
        }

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
                {
                    RefreshSelectedPlaylistTracks();
                    UpdatePageState();
                }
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
        public int LibraryAlbumCount => Albums.Count;
        public int LibraryArtistCount => Artists.Count;

        public bool HasMusicFolder => !string.IsNullOrWhiteSpace(MusicFolder) && Directory.Exists(MusicFolder);
        public bool IsLibraryEmpty => _allTracks.Count == 0;
        public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);
        public bool HasQueueItems => QueueTracks.Count > 0;
        public bool HasRecentlyPlayed => RecentlyPlayed.Count > 0;
        public bool HasRecentlyAdded => RecentlyAdded.Count > 0;
        public bool HasPlaylistArtwork => PlaylistCovers.Any(c => c != null);

        public bool IsQueueOpen
        {
            get => _isQueueOpen;
            set => SetProperty(ref _isQueueOpen, value);
        }

        public string Greeting
        {
            get
            {
                var hour = DateTime.Now.Hour;
                if (hour < 5) return "Up late";
                if (hour < 12) return "Good morning";
                if (hour < 18) return "Good afternoon";
                return "Good evening";
            }
        }

        public string HomeSummary
        {
            get
            {
                if (_allTracks.Count == 0) return string.Empty;
                return $"{CountText(_allTracks.Count, "track")} · {CountText(LibraryAlbumCount, "album")} · {CountText(LibraryArtistCount, "artist")}";
            }
        }

        // The page header is derived from the current page, its selection and the search box.
        public string PageTitle
        {
            get
            {
                if (IsSearching) return $"“{SearchQuery.Trim()}”";
                switch (CurrentPage)
                {
                    case NavPage.Albums: return SelectedAlbum?.Album ?? "Albums";
                    case NavPage.Artists: return SelectedArtist?.Artist ?? "Artists";
                    case NavPage.Folders: return SelectedFolder?.DisplayName ?? "Folders";
                    case NavPage.Favorites: return "Favorites";
                    case NavPage.Playlists: return SelectedPlaylist?.Name ?? "Playlists";
                    case NavPage.Queue: return "Up Next";
                    case NavPage.Wrapped: return "Wrapped";
                    case NavPage.Settings: return "Settings";
                    case NavPage.NowPlaying: return "Now Playing";
                    case NavPage.Home: return Greeting;
                    default: return "Library";
                }
            }
        }

        public string PageEyebrow
        {
            get
            {
                if (IsSearching) return "Search results";
                switch (CurrentPage)
                {
                    case NavPage.Albums when SelectedAlbum != null: return "Album";
                    case NavPage.Artists when SelectedArtist != null: return "Artist";
                    case NavPage.Folders when SelectedFolder != null: return "Folder";
                    case NavPage.Favorites: return "Collection";
                    case NavPage.Playlists when SelectedPlaylist != null: return "Playlist";
                    case NavPage.AllTracks: return "Library";
                    default: return string.Empty;
                }
            }
        }

        public string PageSubtitle
        {
            get
            {
                if (IsSearching) return CountText(DisplayedTracks.Count, "result");
                switch (CurrentPage)
                {
                    case NavPage.Albums when SelectedAlbum != null:
                        return $"{SelectedAlbum.TrackCountText} · {SelectedAlbum.TotalDurationText}";
                    case NavPage.Artists when SelectedArtist != null:
                        return SelectedArtist.SummaryText;
                    case NavPage.Folders when SelectedFolder != null:
                        return SelectedFolder.FolderPath;
                    case NavPage.Favorites:
                        return DisplayedTracks.Count == 0
                            ? string.Empty
                            : $"{CountText(DisplayedTracks.Count, "track")} · {DurationFormat.FormatLongDuration(DisplayedTracks.Sum(t => t.DurationSeconds))}";
                    case NavPage.Playlists when SelectedPlaylist != null:
                        return SelectedPlaylist.TrackCountText;
                    case NavPage.AllTracks:
                        return HomeSummary;
                    default:
                        return string.Empty;
                }
            }
        }

        /// <summary>Names the artwork tile shown beside a page title: cover, mosaic, initials, folder, heart, disc or search.</summary>
        public string PageTile
        {
            get
            {
                if (IsSearching) return "search";
                switch (CurrentPage)
                {
                    case NavPage.Albums when SelectedAlbum != null: return "cover";
                    case NavPage.Artists when SelectedArtist != null: return "initials";
                    case NavPage.Folders when SelectedFolder != null: return "folder";
                    case NavPage.Favorites: return "heart";
                    case NavPage.Playlists when SelectedPlaylist != null: return HasPlaylistArtwork ? "mosaic" : "playlist";
                    case NavPage.AllTracks: return "disc";
                    default: return "disc";
                }
            }
        }

        public BitmapImage? PageArtwork => PageTile == "cover" ? SelectedAlbum?.CoverImage : null;

        /// <summary>The artist named on an album page, shown as a link to the artist.</summary>
        public string PageArtist => IsAlbumPage ? SelectedAlbum?.Artist ?? string.Empty : string.Empty;

        public bool CanGoBack => IsSearching || IsAlbumPage || IsArtistPage || IsFolderPage || IsPlaylistPage;
        public bool ShowSortControls => IsSearching || IsLibraryPage || IsFavoritesPage;

        public bool IsAlbumPage { get; private set; }
        public bool IsArtistPage { get; private set; }
        public bool IsFolderPage { get; private set; }
        public bool IsPlaylistPage { get; private set; }
        public bool IsFavoritesPage { get; private set; }
        public bool IsLibraryPage { get; private set; }

        public bool ShowListPage { get; private set; }
        public bool ShowAlbumsGrid { get; private set; }
        public bool ShowArtistsGrid { get; private set; }
        public bool ShowFoldersGrid { get; private set; }
        public bool ShowPlaylistsHome { get; private set; }
        public bool ShowHome { get; private set; }
        public bool ShowWrapped { get; private set; }
        public bool ShowSettings { get; private set; }
        public bool ShowNowPlaying { get; private set; }

        /// <summary>No music folder chosen yet, or a chosen folder that holds no music.</summary>
        public bool ShowWelcome { get; private set; }
        public bool ShowLibraryEmpty { get; private set; }
        public bool ShowSearchTools { get; private set; }
        public bool ShowPageMore { get; private set; }

        public string EmptyListTitle { get; private set; } = string.Empty;
        public string EmptyListMessage { get; private set; } = string.Empty;

        private static readonly string[] PageStateProperties =
        {
            nameof(PageTitle), nameof(PageEyebrow), nameof(PageSubtitle), nameof(PageTile), nameof(PageArtwork),
            nameof(PageArtist), nameof(CanGoBack), nameof(IsSearching), nameof(ShowSortControls),
            nameof(IsAlbumPage), nameof(IsArtistPage), nameof(IsFolderPage), nameof(IsPlaylistPage),
            nameof(IsFavoritesPage), nameof(IsLibraryPage),
            nameof(ShowListPage), nameof(ShowAlbumsGrid), nameof(ShowArtistsGrid), nameof(ShowFoldersGrid),
            nameof(ShowPlaylistsHome), nameof(ShowHome), nameof(ShowWrapped), nameof(ShowSettings), nameof(ShowNowPlaying),
            nameof(ShowWelcome), nameof(ShowLibraryEmpty), nameof(ShowSearchTools), nameof(ShowPageMore), nameof(HasMusicFolder), nameof(IsLibraryEmpty),
            nameof(HomeSummary), nameof(EmptyListTitle), nameof(EmptyListMessage)
        };

        #endregion

        #region Initialization & Library Scanning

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
            RefreshHome();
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
            var keepOrder = false;
            if (IsSearching)
            {
                source = _allTracks;
            }
            else
            {
                switch (CurrentPage)
                {
                    case NavPage.Favorites:
                        source = _allTracks.Where(t => t.IsFavorite);
                        break;
                    case NavPage.Albums when SelectedAlbum != null:
                        source = SelectedAlbum.Tracks;
                        keepOrder = true; // keep the running order of the album
                        break;
                    case NavPage.Artists when SelectedArtist != null:
                        source = SelectedArtist.Tracks;
                        break;
                    case NavPage.Folders when SelectedFolder != null:
                        source = SelectedFolder.Tracks;
                        break;
                    case NavPage.Playlists when SelectedPlaylist != null:
                        source = PlaylistTracks;
                        keepOrder = true; // keep the order chosen for the playlist
                        break;
                    default:
                        source = _allTracks;
                        break;
                }
            }

            if (IsSearching)
            {
                var q = SearchQuery.Trim();
                source = source.Where(t =>
                    t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Album.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));
            }

            if (!keepOrder)
                source = ApplySort(source);

            DisplayedTracks.Clear();
            foreach (var t in source)
                DisplayedTracks.Add(t);

            UpdatePageState();
        }

        /// <summary>Works out which page is showing and everything the header needs, then notifies the view.</summary>
        private void UpdatePageState()
        {
            var searching = IsSearching;
            IsAlbumPage = !searching && CurrentPage == NavPage.Albums && SelectedAlbum != null;
            IsArtistPage = !searching && CurrentPage == NavPage.Artists && SelectedArtist != null;
            IsFolderPage = !searching && CurrentPage == NavPage.Folders && SelectedFolder != null;
            IsPlaylistPage = !searching && CurrentPage == NavPage.Playlists && SelectedPlaylist != null;
            IsFavoritesPage = !searching && CurrentPage == NavPage.Favorites;
            IsLibraryPage = !searching && CurrentPage == NavPage.AllTracks;

            ShowListPage = searching || IsAlbumPage || IsArtistPage || IsFolderPage || IsPlaylistPage || IsFavoritesPage || IsLibraryPage;
            ShowAlbumsGrid = !searching && CurrentPage == NavPage.Albums && SelectedAlbum == null;
            ShowArtistsGrid = !searching && CurrentPage == NavPage.Artists && SelectedArtist == null;
            ShowFoldersGrid = !searching && CurrentPage == NavPage.Folders && SelectedFolder == null;
            ShowPlaylistsHome = !searching && CurrentPage == NavPage.Playlists && SelectedPlaylist == null;
            ShowHome = !searching && CurrentPage == NavPage.Home;
            ShowWrapped = !searching && CurrentPage == NavPage.Wrapped;
            ShowSettings = !searching && CurrentPage == NavPage.Settings;
            ShowNowPlaying = CurrentPage == NavPage.NowPlaying;

            var browsing = ShowHome || ShowListPage || ShowAlbumsGrid || ShowArtistsGrid || ShowFoldersGrid || ShowPlaylistsHome;
            ShowWelcome = browsing && !HasMusicFolder;
            ShowLibraryEmpty = browsing && HasMusicFolder && IsLibraryEmpty && !IsScanning;
            ShowSearchTools = !ShowWelcome && !ShowLibraryEmpty;
            ShowPageMore = IsAlbumPage || IsArtistPage || IsFolderPage || IsPlaylistPage;

            (EmptyListTitle, EmptyListMessage) = IsSearching
                ? ("No matches", "Try another title, artist or album, or clear the search to go back.")
                : IsFavoritesPage
                    ? ("Nothing favorited yet", "Tap the heart on any track and it will be waiting for you here.")
                    : IsPlaylistPage
                        ? ("This playlist is empty", "Right-click any track and choose Add to playlist to start it.")
                        : ("No tracks", string.Empty);

            foreach (var name in PageStateProperties)
                OnPropertyChanged(name);
        }

        private void GoBack()
        {
            if (IsSearching)
            {
                SearchQuery = string.Empty;
                return;
            }

            GoBackFromGroup();
        }

        private void GoBackFromGroup()
        {
            SelectedAlbum = null;
            SelectedArtist = null;
            SelectedFolder = null;
            RefreshDisplayedTracks();
        }

        private void ToggleNowPlaying()
        {
            if (CurrentPage == NavPage.NowPlaying)
                CurrentPage = _pageBeforeNowPlaying;
            else
                CurrentPage = NavPage.NowPlaying;
        }

        private void RefreshHome()
        {
            // One card per album, so a run of tracks from the same record does not fill the whole shelf.
            RecentlyPlayed.Clear();
            var seenAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _db.GetRecentlyPlayedPaths(24))
            {
                var track = _allTracks.FirstOrDefault(t => t.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (track == null || !seenAlbums.Add($"{track.Artist}\0{track.Album}"))
                    continue;

                var album = Albums.FirstOrDefault(a => a.Album.Equals(track.Album, StringComparison.OrdinalIgnoreCase));
                RecentlyPlayed.Add(new ShelfItem
                {
                    Title = track.Title,
                    Subtitle = track.Artist,
                    Artwork = _artwork.LoadImage(track.ArtworkPath, 300),
                    Track = track,
                    Album = album
                });
                if (RecentlyPlayed.Count == 8)
                    break;
            }

            RecentlyAdded.Clear();
            foreach (var album in Albums.OrderByDescending(a => a.LatestAddedUtc).ThenBy(a => a.Album, StringComparer.OrdinalIgnoreCase).Take(8))
            {
                RecentlyAdded.Add(new ShelfItem
                {
                    Title = album.Album,
                    Subtitle = album.Artist,
                    Artwork = album.CoverImage,
                    Album = album
                });
            }

            OnPropertyChanged(nameof(HasRecentlyPlayed));
            OnPropertyChanged(nameof(HasRecentlyAdded));
        }

        private void UpdatePlaylistCovers()
        {
            Array.Clear(PlaylistCovers, 0, PlaylistCovers.Length);
            var paths = (SelectedPlaylist == null ? Enumerable.Empty<Track>() : PlaylistTracks)
                .Select(t => t.ArtworkPath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(PlaylistCovers.Length)
                .ToList();

            for (var i = 0; i < paths.Count; i++)
                PlaylistCovers[i] = _artwork.LoadImage(paths[i], 200);

            OnPropertyChanged(nameof(HasPlaylistArtwork));
        }

        private static string CountText(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";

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

        // Dragging the volume fires dozens of changes a second; write the setting once the drag settles.
        private void ScheduleVolumeSave()
        {
            _volumeSaveTimer.Stop();
            _volumeSaveTimer.Start();
        }

        private void PlayNextTrack(Track? track)
        {
            if (track != null)
                PlayTracksNext(new[] { track });
        }

        private void AddTrackToQueue(Track? track)
        {
            if (track != null)
                AddTracksToQueue(new[] { track });
        }

        /// <summary>Plays the given tracks as the new queue, starting at the anchor (or the first one).</summary>
        public void PlayTracks(IReadOnlyList<Track> tracks, Track? anchor = null, bool shuffle = false)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            var index = anchor != null ? list.FindIndex(t => t.Id == anchor.Id) : -1;
            if (index < 0)
                index = 0;

            // A single track from the list on screen plays that list as its context;
            // a multi-selection becomes the queue on its own.
            if (list.Count == 1 && DisplayedTracks.Any(t => t.Id == list[0].Id))
            {
                PlayTrackFromContext(list[0]);
                return;
            }

            PlayList(list, index, shuffle);
        }

        /// <summary>Queues the tracks right after the current one, keeping their order.</summary>
        public void PlayTracksNext(IReadOnlyList<Track> tracks)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            for (var i = list.Count - 1; i >= 0; i--)
                _queue.PlayNext(list[i]);

            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = list.Count == 1 ? $"Playing next: {list[0].Title}" : $"{list.Count} tracks playing next";
        }

        public void AddTracksToQueue(IReadOnlyList<Track> tracks)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            foreach (var t in list)
                _queue.AddToEnd(t);

            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = list.Count == 1 ? $"Added to queue: {list[0].Title}" : $"{list.Count} tracks added to queue";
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
            OnPropertyChanged(nameof(HasQueueItems));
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
            if (track != null)
                SetTracksFavorite(new[] { track }, !track.IsFavorite);
        }

        public void SetTracksFavorite(IReadOnlyList<Track> tracks, bool favorite)
        {
            var changed = false;
            foreach (var t in tracks)
            {
                if (t == null || t.IsFavorite == favorite)
                    continue;
                t.IsFavorite = favorite;
                _db.SetFavorite(t.Id, favorite);
                changed = true;
            }

            if (changed && CurrentPage == NavPage.Favorites)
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
            if (SelectedPlaylist != null)
            {
                var tracks = _db.GetPlaylistTracks(SelectedPlaylist.Id);
                foreach (var t in tracks)
                {
                    var live = _allTracks.FirstOrDefault(a => a.Id == t.Id);
                    PlaylistTracks.Add(live ?? t);
                }
                SelectedPlaylist.TrackCount = PlaylistTracks.Count;
            }

            UpdatePlaylistCovers();
            if (CurrentPage == NavPage.Playlists && !IsSearching)
                RefreshDisplayedTracks();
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
            AddTracksToPlaylist(playlist, new[] { track });
        }

        public void AddTracksToPlaylist(Playlist playlist, IReadOnlyList<Track> tracks)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            foreach (var t in list)
                _db.AddTrackToPlaylist(playlist.Id, t.Id);

            playlist.TrackCount = _db.GetPlaylistTracks(playlist.Id).Count;
            if (SelectedPlaylist?.Id == playlist.Id)
                RefreshSelectedPlaylistTracks();

            StatusMessage = list.Count == 1
                ? $"Added “{list[0].Title}” to {playlist.Name}"
                : $"{list.Count} tracks added to {playlist.Name}";
        }

        public void RemoveTracksFromSelectedPlaylist(IReadOnlyList<Track> tracks)
        {
            if (SelectedPlaylist == null) return;

            var any = false;
            foreach (var t in tracks.Where(t => t != null))
            {
                _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, t.Id);
                any = true;
            }

            if (any)
                RefreshSelectedPlaylistTracks();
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
            _volumeSaveTimer.Stop();
            _db.SaveSettings(_settings);
            _history.Flush();
            SaveQueueState();
            _scanner.Dispose();
            _player.Dispose();
        }
    }
}
