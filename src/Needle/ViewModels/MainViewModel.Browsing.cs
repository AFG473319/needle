using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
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

        // Pages, navigation, search and the home shelves
        private NavPage _currentPage = NavPage.Home;
        private NavPage _pageBeforeNowPlaying = NavPage.Home;
        private bool _isQueueOpen;
        private string _searchQuery = string.Empty;
        private SortField _sortField = SortField.Title;
        private bool _sortAscending = true;
        private SortField _orderedPageSortField = SortField.TrackOrder;
        private bool _orderedPageSortAscending = true;
        private string _statusMessage = string.Empty;
        private AlbumGroup? _selectedAlbum;
        private ArtistGroup? _selectedArtist;
        private FolderGroup? _selectedFolder;
        private Playlist? _selectedPlaylist;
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
                    {
                        RefreshWrappedYears();
                        RefreshWrapped();
                    }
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
        public int LibraryTrackCount => _allTracks.Count;
        public int LibraryAlbumCount => Albums.Count;
        public int LibraryArtistCount => Artists.Count;

        public bool HasMusicFolder => _hasMusicFolder;
        public bool IsLibraryEmpty => _allTracks.Count == 0;
        public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);
        public bool HasQueueItems => QueueTracks.Count > 0;
        public int CurrentQueueIndex => _queue.CurrentIndex;

        internal void NotifyCurrentQueueIndex() => OnPropertyChanged(nameof(CurrentQueueIndex));
        public bool HasRecentlyPlayed => RecentlyPlayed.Count > 0;
        public bool HasRecentlyAdded => RecentlyAdded.Count > 0;
        public bool HasPlaylistArtwork => PlaylistCovers.Any(c => c != null);

        public bool IsQueueOpen
        {
            get => _isQueueOpen;
            set => SetProperty(ref _isQueueOpen, value);
        }

        private bool _isDetailPanelOpen;

        /// <summary>The right-hand panel with the current track, its lyrics and what is up next (session-only, like Spotify's).</summary>
        public bool IsDetailPanelOpen
        {
            get => _isDetailPanelOpen;
            set => SetProperty(ref _isDetailPanelOpen, value);
        }

        /// <summary>Assembly version shown in Settings; never drifts from the built binary.</summary>
        public string AppVersion
        {
            get
            {
                var version = Application.Current?.GetType().Assembly.GetName().Version;
                return version == null ? "Needle" : $"Needle {version.Major}.{version.Minor}.{version.Build}";
            }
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
                return $"{CountText(_allTracks.Count, "song")} · {CountText(LibraryAlbumCount, "album")} · {CountText(LibraryArtistCount, "artist")}";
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
                    case NavPage.Download: return "Download";
                    case NavPage.NowPlaying: return "Now Playing";
                    case NavPage.Home: return Greeting;
                    case NavPage.AllTracks: return "Songs";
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
                            : $"{CountText(DisplayedTracks.Count, "song")} · {DurationFormat.FormatLongDuration(DisplayedTracks.Sum(t => t.DurationSeconds))}";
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
                    case NavPage.Artists when SelectedArtist?.Image != null: return "cover";
                    case NavPage.Artists when SelectedArtist != null: return "initials";
                    case NavPage.Folders when SelectedFolder != null: return "folder";
                    case NavPage.Favorites: return "heart";
                    case NavPage.Playlists when SelectedPlaylist != null: return HasPlaylistArtwork ? "mosaic" : "playlist";
                    default: return "disc";
                }
            }
        }

        public ImageSource? PageArtwork => SelectedArtist?.Image is { } art && CurrentPage == NavPage.Artists ? art : SelectedAlbum?.CoverImage;

        /// <summary>The artist named on an album page, shown as a link to the artist.</summary>
        public string PageArtist => IsAlbumPage ? SelectedAlbum?.Artist ?? string.Empty : string.Empty;

        public bool CanGoBack => IsSearching || _historyIndex > 0;
        public bool CanGoForward => !IsSearching && _historyIndex >= 0 && _historyIndex < _navHistory.Count - 1;
        public bool ShowSortControls => IsSearching || IsLibraryPage || IsFavoritesPage;

        // Album and playlist pages keep their running order until the user clicks a column header;
        // that local sort must not change the global sort used by Songs and other library pages.
        private bool IsOrderedListPage => !IsSearching
            && ((CurrentPage == NavPage.Albums && SelectedAlbum != null)
                || (CurrentPage == NavPage.Playlists && SelectedPlaylist != null));
        private SortField EffectiveSortField => IsOrderedListPage ? _orderedPageSortField : SortField;
        public bool EffectiveSortAscending => IsOrderedListPage ? _orderedPageSortAscending : SortAscending;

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
        public bool ShowDownload { get; private set; }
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
            nameof(PageArtist), nameof(Greeting), nameof(CanGoBack), nameof(CanGoForward), nameof(IsSearching), nameof(ShowSortControls),
            nameof(IsAlbumPage), nameof(IsArtistPage), nameof(IsFolderPage), nameof(IsPlaylistPage),
            nameof(IsFavoritesPage), nameof(IsLibraryPage),
            nameof(ShowListPage), nameof(ShowAlbumsGrid), nameof(ShowArtistsGrid), nameof(ShowFoldersGrid),
            nameof(ShowPlaylistsHome), nameof(ShowHome), nameof(ShowWrapped), nameof(ShowSettings), nameof(ShowDownload), nameof(ShowNowPlaying),
            nameof(ShowWelcome), nameof(ShowLibraryEmpty), nameof(ShowSearchTools), nameof(ShowPageMore), nameof(HasMusicFolder), nameof(IsLibraryEmpty),
            nameof(HomeSummary), nameof(EmptyListTitle), nameof(EmptyListMessage), nameof(MissingInfoText), nameof(MissingLyricsText), nameof(HasCurrentAlbum),
            nameof(IsTitleSort), nameof(IsAlbumSort), nameof(IsDurationSort), nameof(EffectiveSortAscending)
        };


        /// <summary>Clears an active search before navigating to a concrete page, so the search
        /// overlay cannot mask the target (see UpdatePageState).</summary>
        private void ClearSearchForNavigation()
        {
            if (_searchQuery.Length == 0)
                return;
            _searchQuery = string.Empty;
            OnPropertyChanged(nameof(SearchQuery));
            OnPropertyChanged(nameof(IsSearching));
        }

        private void NavigateTo(object? param)
        {
            var target = param switch
            {
                NavPage page => page,
                string str when Enum.TryParse<NavPage>(str, true, out var parsed) => parsed,
                _ => (NavPage?)null
            };
            if (target == null)
                return;

            // Search results are an overlay on browsing, not a page of their own. Leaving them
            // through navigation must clear the query, otherwise ShowListPage masks the page
            // the user just asked for (Settings, Home, Wrapped, ...).
            _searchQuery = string.Empty;
            SelectedAlbum = null;
            SelectedArtist = null;
            SelectedFolder = null;
            CurrentPage = target.Value;
            if (target.Value == NavPage.Download)
                RefreshYtDlpStatus();
            // CurrentPage's setter is a no-op when the same page is clicked again, so refresh
            // explicitly to clear any stale group selection or search results.
            RefreshDisplayedTracks();
            OnPropertyChanged(nameof(SearchQuery));
            PushHistory();
        }

        private void RefreshDisplayedTracks()
        {
            IEnumerable<Track> source;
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
                        break;
                    case NavPage.Artists when SelectedArtist != null:
                        source = SelectedArtist.Tracks;
                        break;
                    case NavPage.Folders when SelectedFolder != null:
                        source = SelectedFolder.Tracks;
                        break;
                    case NavPage.Playlists when SelectedPlaylist != null:
                        source = PlaylistTracks;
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

            source = ApplySort(source, EffectiveSortField, EffectiveSortAscending);

            DisplayedTracks.Clear();
            foreach (var t in source)
                DisplayedTracks.Add(t);

            UpdatePageState();
        }

        /// <summary>Works out which page is showing and everything the header needs, then notifies the view.</summary>
        private void UpdatePageState()
        {
            // Now Playing covers the whole page area; suppress the underlying layers so only
            // one page layer is ever visible at a time.
            var nowPlaying = CurrentPage == NavPage.NowPlaying;
            var searching = IsSearching && !nowPlaying;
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
            ShowDownload = !searching && CurrentPage == NavPage.Download;
            ShowNowPlaying = nowPlaying;

            var browsing = !searching && (ShowHome || ShowListPage || ShowAlbumsGrid || ShowArtistsGrid || ShowFoldersGrid || ShowPlaylistsHome);
            ShowWelcome = browsing && !HasMusicFolder;
            ShowLibraryEmpty = browsing && HasMusicFolder && IsLibraryEmpty && !IsScanning;
            ShowSearchTools = !ShowWelcome && !ShowLibraryEmpty && !nowPlaying && !ShowSettings && !ShowDownload && !ShowWrapped;
            ShowPageMore = IsLibraryPage || IsFavoritesPage || IsAlbumPage || IsArtistPage || IsFolderPage || IsPlaylistPage;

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

        // Browser-style navigation history for pages and sub-pages.
        private sealed record NavEntry(NavPage Page, AlbumGroup? Album, ArtistGroup? Artist, FolderGroup? Folder, Playlist? Playlist);
        private readonly List<NavEntry> _navHistory = new();
        private int _historyIndex = -1;
        private bool _navigatingHistory;

        private NavEntry CurrentEntry() => new(CurrentPage, SelectedAlbum, SelectedArtist, SelectedFolder, SelectedPlaylist);

        private static bool SameEntry(NavEntry a, NavEntry b)
        {
            if (a.Page != b.Page) return false;
            return a.Page switch
            {
                NavPage.Albums => string.Equals(a.Album?.Album, b.Album?.Album, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(a.Album?.Artist, b.Album?.Artist, StringComparison.OrdinalIgnoreCase),
                NavPage.Artists => string.Equals(a.Artist?.Artist, b.Artist?.Artist, StringComparison.OrdinalIgnoreCase),
                NavPage.Folders => string.Equals(a.Folder?.FolderPath, b.Folder?.FolderPath, StringComparison.OrdinalIgnoreCase),
                NavPage.Playlists => a.Playlist?.Id == b.Playlist?.Id,
                _ => true
            };
        }

        private void PushHistory()
        {
            if (_navigatingHistory || CurrentPage == NavPage.NowPlaying)
                return;

            var entry = CurrentEntry();
            if (_historyIndex >= 0 && _historyIndex < _navHistory.Count && SameEntry(_navHistory[_historyIndex], entry))
                return;

            if (_historyIndex < _navHistory.Count - 1)
                _navHistory.RemoveRange(_historyIndex + 1, _navHistory.Count - _historyIndex - 1);
            _navHistory.Add(entry);
            _historyIndex = _navHistory.Count - 1;
            NotifyHistory();
        }

        private void NotifyHistory()
        {
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
        }

        private void GoBack()
        {
            if (IsSearching)
            {
                SearchQuery = string.Empty;
                return;
            }

            if (_historyIndex > 0)
            {
                _historyIndex--;
                RestoreHistoryEntry(_navHistory[_historyIndex]);
                return;
            }

            GoBackFromGroup();
        }

        private void GoForward()
        {
            if (IsSearching || _historyIndex < 0 || _historyIndex >= _navHistory.Count - 1)
                return;
            _historyIndex++;
            RestoreHistoryEntry(_navHistory[_historyIndex]);
        }

        private void RestoreHistoryEntry(NavEntry entry)
        {
            _navigatingHistory = true;
            try
            {
                if (_searchQuery.Length > 0)
                {
                    _searchQuery = string.Empty;
                    OnPropertyChanged(nameof(SearchQuery));
                    OnPropertyChanged(nameof(IsSearching));
                }

                // Resolve saved groups against the live collections after a rescan; a group
                // that no longer exists falls back to the page itself rather than a stale snapshot.
                SelectedAlbum = entry.Album == null ? null
                    : Albums.FirstOrDefault(a => string.Equals(a.Album, entry.Album.Album, StringComparison.OrdinalIgnoreCase)
                                                 && string.Equals(a.Artist, entry.Album.Artist, StringComparison.OrdinalIgnoreCase));
                SelectedArtist = entry.Artist == null ? null
                    : Artists.FirstOrDefault(a => string.Equals(a.Artist, entry.Artist.Artist, StringComparison.OrdinalIgnoreCase));
                SelectedFolder = entry.Folder == null ? null
                    : Folders.FirstOrDefault(f => string.Equals(f.FolderPath, entry.Folder.FolderPath, StringComparison.OrdinalIgnoreCase));
                SelectedPlaylist = entry.Playlist == null ? null
                    : Playlists.FirstOrDefault(p => p.Id == entry.Playlist.Id);
                CurrentPage = entry.Page;
                if (entry.Page == NavPage.Download)
                    RefreshYtDlpStatus();
                RefreshDisplayedTracks();
            }
            finally
            {
                _navigatingHistory = false;
            }
            NotifyHistory();
        }

        private void GoBackFromGroup()
        {
            SelectedAlbum = null;
            SelectedArtist = null;
            SelectedFolder = null;
            SelectedPlaylist = null;
            RefreshDisplayedTracks();
            PushHistory();
        }

        private void ToggleNowPlaying()
        {
            if (CurrentPage == NavPage.NowPlaying)
                CurrentPage = _pageBeforeNowPlaying;
            else
                CurrentPage = NavPage.NowPlaying;
        }

        private ShelfItem SongCard(Track track)
        {
            var item = new ShelfItem
            {
                Title = track.Title,
                Subtitle = track.Artist,
                Artwork = track.Thumbnail,
                Track = track
            };
            if (item.Artwork == null)
                QueueShelfArtwork(item, track.ArtworkPath);
            return item;
        }

        private ShelfItem AlbumCard(AlbumGroup album)
        {
            var item = new ShelfItem
            {
                Title = album.Album,
                Subtitle = album.Artist,
                Artwork = album.CoverImage,
                Album = album
            };
            if (item.Artwork == null)
                QueueShelfArtwork(item, album.ArtworkPath);
            return item;
        }

        private readonly List<(ShelfItem Item, string Path)> _pendingShelfArtwork = new();

        private void QueueShelfArtwork(ShelfItem item, string? path)
        {
            if (string.IsNullOrEmpty(path))
                return;
            if (!_windowRendered)
            {
                _pendingShelfArtwork.Add((item, path));
                return;
            }
            StartShelfArtwork(new[] { (item, path) });
        }

        private void FlushPendingShelfArtwork()
        {
            if (_pendingShelfArtwork.Count == 0)
                return;
            var pending = _pendingShelfArtwork.ToList();
            _pendingShelfArtwork.Clear();
            StartShelfArtwork(pending);
        }

        private void StartShelfArtwork(IReadOnlyList<(ShelfItem Item, string Path)> items)
        {
            _ = Task.Run(() =>
            {
                using var background = BackgroundPriority.Lower();
                foreach (var (item, path) in items)
                {
                    var image = _artwork.LoadImage(path, 224);
                    if (image == null)
                        continue;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => item.Artwork = image));
                }
            });
        }

        private void RefreshHome()
        {
            // A song is a first-class card; only a multi-track album collapses into one album card.
            // Map every album member once so both shelves classify tracks the same way.
            var albumByPath = new Dictionary<string, AlbumGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var album in Albums)
                foreach (var t in album.Tracks)
                    albumByPath[t.FilePath] = album;

            RecentlyPlayed.Clear();
            var seenPlayedAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenPlayedSongs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in _db.GetRecentlyPlayedPaths(32))
            {
                var track = _allTracks.FirstOrDefault(t => t.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (track == null)
                    continue;

                if (albumByPath.TryGetValue(track.FilePath, out var playedAlbum))
                {
                    if (!seenPlayedAlbums.Add($"{playedAlbum.Artist}\0{playedAlbum.Album}"))
                        continue;
                    RecentlyPlayed.Add(AlbumCard(playedAlbum));
                }
                else
                {
                    if (!seenPlayedSongs.Add($"{track.Artist}\0{track.Title}"))
                        continue;
                    RecentlyPlayed.Add(SongCard(track));
                }
                if (RecentlyPlayed.Count == 8)
                    break;
            }

            RecentlyAdded.Clear();
            var seenAddedAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenAddedSongs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var track in _allTracks.OrderByDescending(t => t.DateAddedUtc).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase))
            {
                if (albumByPath.TryGetValue(track.FilePath, out var addedAlbum))
                {
                    if (!seenAddedAlbums.Add($"{addedAlbum.Artist}\0{addedAlbum.Album}"))
                        continue;
                    RecentlyAdded.Add(AlbumCard(addedAlbum));
                }
                else
                {
                    if (!seenAddedSongs.Add($"{track.Artist}\0{track.Title}"))
                        continue;
                    RecentlyAdded.Add(SongCard(track));
                }
                if (RecentlyAdded.Count == 8)
                    break;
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

            NotifyPlaylistCoversChanged();
        }


    }
}
