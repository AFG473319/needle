using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    /// <summary>The download page: yt-dlp searches and downloads, started only by the
    /// page's own buttons. Finished files land in the chosen folder and, when that folder
    /// is inside the music folder, join the library through the normal scan.</summary>
    public sealed partial class MainViewModel
    {
        private CancellationTokenSource? _downloadStop;
        private CancellationTokenSource? _downloadThumbsStop;
        private string _downloadQuery = string.Empty;
        private DownloadSource _downloadSource = DownloadSource.YouTube;
        private DownloadResultItem? _selectedDownloadResult;
        private bool _isDownloadBusy;
        private bool _isSearchingDownloads;
        private bool _isYtDlpAvailable;
        private int _savedCookieCount;
        private string _downloadStatusText = string.Empty;
        private double _downloadProgressPercent;

        public ObservableCollection<DownloadResultItem> DownloadResults { get; } = new();

        public string DownloadQuery
        {
            get => _downloadQuery;
            set
            {
                if (SetProperty(ref _downloadQuery, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(SearchButtonText));
                    SearchDownloadsCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public DownloadSource DownloadSource
        {
            get => _downloadSource;
            set
            {
                if (SetProperty(ref _downloadSource, value))
                {
                    OnPropertyChanged(nameof(DownloadSearchHint));
                    OnPropertyChanged(nameof(CookieSectionTitle));
                }
            }
        }

        public string DownloadSearchHint => _downloadSource == DownloadSource.SoundCloud
            ? "Search SoundCloud for public tracks, or paste a SoundCloud link to download it directly."
            : "Paste a link and press Download link to save it directly, or type a song and artist to search.";

        public string CookieSectionTitle => _downloadSource == DownloadSource.SoundCloud
            ? "COOKIES FOR YOUTUBE & SOUNDCLOUD"
            : "COOKIES FOR YOUTUBE";

        public string SearchButtonText => _isSearchingDownloads
            ? "Searching…"
            : MatchesHttpUrl(_downloadQuery) ? "Download link" : "Search";

        public DownloadResultItem? SelectedDownloadResult
        {
            get => _selectedDownloadResult;
            set
            {
                if (SetProperty(ref _selectedDownloadResult, value))
                    DownloadSelectedCommand?.RaiseCanExecuteChanged();
            }
        }

        /// <summary>A download (not a search) is running: the progress bar and percentage belong to it.</summary>
        public bool IsDownloadBusy
        {
            get => _isDownloadBusy;
            private set
            {
                if (SetProperty(ref _isDownloadBusy, value))
                    RaiseDownloadState();
            }
        }

        /// <summary>A search is running. Kept apart from <see cref="IsDownloadBusy"/> so the
        /// page can show a searching indicator instead of a download progress bar.</summary>
        public bool IsSearchingDownloads
        {
            get => _isSearchingDownloads;
            private set
            {
                if (SetProperty(ref _isSearchingDownloads, value))
                {
                    OnPropertyChanged(nameof(SearchButtonText));
                    RaiseDownloadState();
                }
            }
        }

        /// <summary>True while any yt-dlp work (search or download) is in flight.</summary>
        public bool IsDownloadWorking => IsDownloadBusy || IsSearchingDownloads;

        private void RaiseDownloadState()
        {
            OnPropertyChanged(nameof(IsDownloadWorking));
            SearchDownloadsCommand?.RaiseCanExecuteChanged();
            DownloadSelectedCommand?.RaiseCanExecuteChanged();
            CancelDownloadCommand?.RaiseCanExecuteChanged();
            ChooseDownloadFolderCommand?.RaiseCanExecuteChanged();
            OpenCookiesSetupCommand?.RaiseCanExecuteChanged();
        }

        public bool IsYtDlpAvailable
        {
            get => _isYtDlpAvailable;
            private set
            {
                if (SetProperty(ref _isYtDlpAvailable, value))
                    OnPropertyChanged(nameof(ShowYtDlpMissing));
            }
        }

        public bool ShowYtDlpMissing => !IsYtDlpAvailable;

        public string DownloadStatusText
        {
            get => _downloadStatusText;
            private set => SetProperty(ref _downloadStatusText, value);
        }

        public double DownloadProgressPercent
        {
            get => _downloadProgressPercent;
            private set => SetProperty(ref _downloadProgressPercent, value);
        }

        /// <summary>Folder downloads are saved to. Defaults to the music folder until the user picks another.</summary>
        public string DownloadFolder
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_settings.DownloadFolder))
                    return _settings.DownloadFolder!;
                if (!string.IsNullOrWhiteSpace(MusicFolder))
                    return MusicFolder!;
                return DefaultDownloadFolder();
            }
            set
            {
                var folder = (value ?? string.Empty).Trim();
                var current = folder.Length == 0 ? null : folder;
                if (string.Equals(_settings.DownloadFolder, current, StringComparison.OrdinalIgnoreCase))
                    return;
                _settings.DownloadFolder = current;
                SaveSettingsSafe();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDownloadFolderInLibrary));
            }
        }

        /// <summary>True when the download folder sits inside the music folder, so finished
        /// downloads are picked up by the library scan.</summary>
        public bool IsDownloadFolderInLibrary
        {
            get
            {
                var music = MusicFolder;
                var folder = DownloadFolder;
                return !string.IsNullOrWhiteSpace(music)
                       && !string.IsNullOrWhiteSpace(folder)
                       && DownloadService.IsPathInside(folder, music!);
            }
        }

        private static string DefaultDownloadFolder()
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            return !string.IsNullOrWhiteSpace(music)
                ? music
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        }

        private static bool MatchesHttpUrl(string? text) => DownloadService.IsHttpUrl(text, out _);

        internal void RefreshYtDlpStatus()
        {
            try { IsYtDlpAvailable = new DownloadService().IsAvailable; }
            catch { IsYtDlpAvailable = false; }
            RefreshCookieStatus();
        }

        /// <summary>True when at least one cookie row is saved in Needle's local cookie file.</summary>
        public bool HasSavedYtDlpCookies => _savedCookieCount > 0;

        public bool UseYtDlpCookies
        {
            get => _settings.YtDlpCookiesEnabled;
            set
            {
                if (_settings.YtDlpCookiesEnabled == value)
                    return;
                _settings.YtDlpCookiesEnabled = value;
                SaveSettingsSafe();
                RefreshCookieStatus();
            }
        }

        private string CookieFilePath => Path.Combine(_db.DataDirectory, "cookies", "cookies.txt");

        public string CookieStatusText
        {
            get
            {
                var fileMissing = !File.Exists(CookieFilePath);
                if (_savedCookieCount > 0)
                {
                    return UseYtDlpCookies
                        ? $"On — {_savedCookieCount} cookie rows saved locally and sent to yt-dlp on searches and downloads."
                        : $"{_savedCookieCount} cookie rows saved, currently off. Turn them on below or remove them.";
                }
                if (UseYtDlpCookies && fileMissing)
                    return "Turned on, but the cookie file is missing — open Set up cookies to add cookies again.";
                return "Off — only needed when YouTube blocks downloads with a \"Sign in to confirm you're not a bot\" check.";
            }
        }

        private void RefreshCookieStatus()
        {
            try { _savedCookieCount = CookieJarService.CountSavedCookies(CookieFilePath); }
            catch { _savedCookieCount = 0; }
            OnPropertyChanged(nameof(HasSavedYtDlpCookies));
            OnPropertyChanged(nameof(UseYtDlpCookies));
            OnPropertyChanged(nameof(CookieStatusText));
        }

        private string? ActiveCookieFilePath()
        {
            if (!_settings.YtDlpCookiesEnabled)
                return null;
            var path = CookieFilePath;
            return File.Exists(path) ? path : null;
        }

        private void OpenCookiesSetup()
        {
            var dialog = new Views.CookiesDialog(_savedCookieCount, UseYtDlpCookies);
            if (Application.Current?.MainWindow is Window owner && !ReferenceEquals(owner, dialog))
                dialog.Owner = owner;
            if (dialog.ShowDialog() != true)
            {
                RefreshCookieStatus();
                return;
            }

            if (dialog.Action == Views.CookieDialogAction.Remove)
            {
                CookieJarService.DeleteCookies(CookieFilePath);
                _settings.YtDlpCookiesEnabled = false;
                SaveSettingsSafe();
                RefreshCookieStatus();
                DownloadStatusText = "Saved YouTube cookies removed. Searches and downloads no longer use them.";
                return;
            }

            if (dialog.Action == Views.CookieDialogAction.Save)
            {
                try
                {
                    if (dialog.NormalizedContent.Length > 0)
                        CookieJarService.SaveCookies(dialog.NormalizedContent, CookieFilePath);
                    _settings.YtDlpCookiesEnabled = true;
                    SaveSettingsSafe();
                    RefreshCookieStatus();
                    DownloadStatusText = $"{dialog.CookieCount} cookies saved and turned on for YouTube searches and downloads.";
                }
                catch (Exception ex)
                {
                    DownloadStatusText = "Couldn't save the cookie file: " + ex.Message;
                }
            }
        }

        private bool CanSearchDownloads()
        {
            var query = (_downloadQuery ?? string.Empty).Trim();
            return !IsDownloadWorking && query.Length >= 2;
        }

        private async Task SearchDownloadsAsync()
        {
            if (IsDownloadWorking)
                return;
            var query = (_downloadQuery ?? string.Empty).Trim();
            if (query.Length < 2)
            {
                DownloadStatusText = "Type a song name, or paste a link.";
                return;
            }

            // A pasted link skips the results list and downloads directly.
            if (DownloadService.IsHttpUrl(query, out var url))
            {
                await StartDownloadAsync(url, null);
                return;
            }

            var service = new DownloadService();
            if (!service.IsAvailable)
            {
                RefreshYtDlpStatus();
                DownloadStatusText = "yt-dlp wasn't found on this computer.";
                return;
            }

            var stop = BeginDownloadOperation(searching: true);
            _downloadThumbsStop?.Cancel();
            _downloadThumbsStop?.Dispose();
            _downloadThumbsStop = new CancellationTokenSource();
            var thumbToken = _downloadThumbsStop.Token;
            DownloadResults.Clear();
            SelectedDownloadResult = null;
            DownloadProgressPercent = 0;
            DownloadStatusText = string.Empty;
            try
            {
                var results = await service.SearchAsync(query, _settings.ProxyAddress, stop.Token, ActiveCookieFilePath(), DownloadSource);
                foreach (var result in results)
                    DownloadResults.Add(result);
                SelectedDownloadResult = DownloadResults.FirstOrDefault();
                DownloadStatusText = results.Count == 0
                    ? "No results for that search. Try the song and artist, or paste a link."
                    : $"{results.Count} result{(results.Count == 1 ? "" : "s")} — pick one and press Download.";

                // Thumbnails belong to this explicit Download-page search; they load from a
                // local cache when already fetched and never block the results list.
                _ = LoadDownloadThumbnailsAsync(results, _settings.ProxyAddress, thumbToken);
            }
            catch (OperationCanceledException)
            {
                DownloadStatusText = "Search stopped.";
            }
            catch (Exception ex)
            {
                DownloadStatusText = FriendlyDownloadError(ex, _settings.YtDlpCookiesEnabled);
            }
            finally
            {
                EndDownloadOperation(stop);
            }
        }

        private async Task DownloadSelectedAsync()
        {
            var selected = SelectedDownloadResult;
            if (IsDownloadWorking || selected == null)
                return;
            await StartDownloadAsync(selected.Url, selected);
        }

        private async Task DownloadResultItemAsync(DownloadResultItem? item)
        {
            if (IsDownloadWorking || item == null)
                return;
            SelectedDownloadResult = item;
            await StartDownloadAsync(item.Url, item);
        }

        private async Task StartDownloadAsync(string url, DownloadResultItem? candidate)
        {
            var service = new DownloadService();
            if (!service.IsAvailable)
            {
                RefreshYtDlpStatus();
                DownloadStatusText = "yt-dlp wasn't found on this computer.";
                return;
            }

            var folder = DownloadFolder;
            var stop = BeginDownloadOperation();
            DownloadProgressPercent = 0;
            DownloadStatusText = "Starting download…";
            string? savedFile = null;
            try
            {
                var progress = new Progress<double>(value => DownloadProgressPercent = value);
                var status = new Progress<string>(text => DownloadStatusText = text);
                savedFile = await service.DownloadAsync(
                    url, folder, _settings.ProxyAddress, stop.Token, progress, status, ActiveCookieFilePath());
                if (savedFile != null)
                {
                    savedFile = DownloadService.GiveCleanFileName(savedFile, candidate?.Artist, candidate?.Title);
                    await WriteDownloadedFileTagsAsync(savedFile, url, candidate);
                }
            }
            catch (OperationCanceledException)
            {
                DownloadStatusText = "Download stopped. Any partial file was left in the folder.";
                return;
            }
            catch (Exception ex)
            {
                DownloadStatusText = FriendlyDownloadError(ex, _settings.YtDlpCookiesEnabled);
                return;
            }
            finally
            {
                EndDownloadOperation(stop);
            }

            DownloadProgressPercent = 100;
            var insideLibrary = !string.IsNullOrWhiteSpace(MusicFolder)
                                && DownloadService.IsPathInside(folder, MusicFolder);
            if (insideLibrary && savedFile != null)
            {
                await RescanLibraryAsync();
                ApplyDownloadedTags(savedFile, candidate);
                if (_settings.NormalizeVolume)
                {
                    var track = _allTracks.FirstOrDefault(t =>
                        t.FilePath.Equals(savedFile, StringComparison.OrdinalIgnoreCase));
                    if (track != null && track.LoudnessRmsDb == null)
                        await AnalyzeLoudnessAsync(new[] { track });
                }
                DownloadStatusText = "Downloaded and added to your library.";
            }
            else
            {
                DownloadStatusText = insideLibrary
                    ? "Downloaded."
                    : $"Saved to {folder}. That folder is outside your music folder, so the song won't appear in the library — choose a folder inside it to add downloads automatically.";
            }
            StatusMessage = DownloadStatusText;
        }

        private string SearchThumbCacheDirectory => Path.Combine(_db.ArtworkCacheDirectory, "search-thumbs");

        private async Task LoadDownloadThumbnailsAsync(IReadOnlyList<DownloadResultItem> items, string? proxy, CancellationToken token)
        {
            try
            {
                using var gate = new SemaphoreSlim(4, 4);
                var tasks = items.Where(i => !string.IsNullOrEmpty(i.ThumbnailUrl)).Select(async item =>
                {
                    try
                    {
                        await gate.WaitAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { return; }
                    try
                    {
                        var path = await DownloadService.FetchThumbnailAsync(item.ThumbnailUrl, SearchThumbCacheDirectory, proxy, token).ConfigureAwait(false);
                        if (path == null || token.IsCancellationRequested)
                            return;
                        var image = _artwork.LoadImage(path, 144);
                        if (image == null || token.IsCancellationRequested)
                            return;
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            if (!token.IsCancellationRequested && DownloadResults.Contains(item))
                                item.Thumbnail = image;
                        });
                    }
                    catch { }
                    finally
                    {
                        gate.Release();
                    }
                }).ToList();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch { }
        }

        /// <summary>Writes clean title/artist tags and the thumbnail cover straight into a freshly
        /// downloaded audio file so it is tagged everywhere (other players, folder properties and
        /// Needle after a rescan), not just in Needle's override table. Non-fatal on failure.</summary>
        private async Task WriteDownloadedFileTagsAsync(string savedFile, string url, DownloadResultItem? candidate)
        {
            try
            {
                string? scannedTitle = null, scannedArtist = null;
                if (candidate == null)
                {
                    // Pasted-link downloads have no search item: read whatever tags yt-dlp left.
                    await Task.Run(() =>
                    {
                        try
                        {
                            using var tagFile = TagLib.File.Create(savedFile);
                            scannedTitle = tagFile.Tag.Title;
                            scannedArtist = tagFile.Tag.FirstPerformer;
                        }
                        catch { }
                    }).ConfigureAwait(false);
                }
                var (cleanTitle, cleanArtist) = ComputeCleanDownloadTags(savedFile, candidate, scannedTitle, scannedArtist);
                var thumbUrl = candidate?.ThumbnailUrl ?? string.Empty;
                if (thumbUrl.Length == 0 && DownloadService.TryGetYouTubeVideoId(url, out var videoId))
                    thumbUrl = DownloadService.YouTubeThumbnailUrlForId(videoId);

                string? thumbPath = null;
                if (thumbUrl.Length > 0)
                    thumbPath = await DownloadService.FetchThumbnailAsync(thumbUrl, SearchThumbCacheDirectory, _settings.ProxyAddress).ConfigureAwait(false);

                var coverBytes = thumbPath != null
                    ? await Task.Run(() => TrackFileEditorService.PrepareCoverJpeg(thumbPath)).ConfigureAwait(false)
                    : null;
                var titleToWrite = cleanTitle.Length > 0 ? cleanTitle : null;
                var artistToWrite = cleanArtist.Length > 0 && !MetadataCleanerService.IsUnknownArtist(cleanArtist) ? cleanArtist : null;
                if (titleToWrite == null && artistToWrite == null && coverBytes == null)
                    return;

                await Task.Run(() => TrackFileEditorService.WriteTags(
                    savedFile,
                    new TrackFileEditorService.TagEdit(titleToWrite, artistToWrite, null, null, coverBytes, RemoveCover: false))).ConfigureAwait(false);
            }
            catch { }
        }

        private static (string Title, string Artist) ComputeCleanDownloadTags(string savedFile, DownloadResultItem? candidate, string? scannedTitle = null, string? scannedArtist = null)
        {
            string cleanTitle;
            string cleanArtist;
            if (candidate != null)
            {
                cleanTitle = DownloadService.CleanResultTitle(candidate.Title);
                cleanArtist = DownloadService.CleanChannelName(candidate.Artist);
            }
            else
            {
                var fromTag = MetadataCleanerService.CleanArtistAndTitle(scannedTitle ?? string.Empty, scannedArtist ?? string.Empty);
                if (MetadataCleanerService.IsUnknownArtist(fromTag.Artist) || fromTag.Title.Length == 0)
                    fromTag = MetadataCleanerService.CleanArtistAndTitle(Path.GetFileNameWithoutExtension(savedFile), fromTag.Artist);
                cleanTitle = fromTag.Title;
                cleanArtist = MetadataCleanerService.IsUnknownArtist(fromTag.Artist) ? string.Empty : fromTag.Artist;
            }

            if (cleanTitle.Length == 0)
                cleanTitle = MetadataCleanerService.StripVideoAndNoise(Path.GetFileNameWithoutExtension(savedFile));
            return (cleanTitle, cleanArtist);
        }

        /// <summary>yt-dlp audio sometimes still leaves a raw title in tags; keep the library's
        /// display clean with SQLite overrides too, alongside the tags written to the file.</summary>
        private void ApplyDownloadedTags(string savedFile, DownloadResultItem? candidate)
        {
            var track = _allTracks.FirstOrDefault(t =>
                t.FilePath.Equals(savedFile, StringComparison.OrdinalIgnoreCase));
            if (track == null)
                return;

            var (cleanTitle, cleanArtist) = ComputeCleanDownloadTags(savedFile, candidate, track.Title, track.Artist);

            _overrides.TryGetValue(track.FilePath, out var existing);
            var title = existing?.Title ?? (cleanTitle.Length > 0 ? cleanTitle : null);
            var artist = existing?.Artist ?? (cleanArtist.Length > 0 && !MetadataCleanerService.IsUnknownArtist(cleanArtist)
                ? cleanArtist
                : null);
            if (title == null && artist == null)
                return;

            try
            {
                _db.SaveOverride(track.FilePath, new DatabaseService.Override(title, artist, existing?.Album));
                ApplyMetadata();
                RebuildGroups();
                RefreshDisplayedTracks();
            }
            catch (Exception ex) { ReportPersistenceError("download tags", ex); }
        }

        private void ChooseDownloadFolder()
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Save downloads to this folder",
                Multiselect = false
            };
            if (Directory.Exists(DownloadFolder))
                dialog.InitialDirectory = DownloadFolder;
            else if (!string.IsNullOrWhiteSpace(MusicFolder) && Directory.Exists(MusicFolder))
                dialog.InitialDirectory = MusicFolder;

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
                DownloadFolder = dialog.FolderName;
        }

        private CancellationTokenSource BeginDownloadOperation(bool searching = false)
        {
            _downloadStop?.Dispose();
            var stop = new CancellationTokenSource();
            _downloadStop = stop;
            if (searching)
                IsSearchingDownloads = true;
            else
                IsDownloadBusy = true;
            return stop;
        }

        private void EndDownloadOperation(CancellationTokenSource stop)
        {
            IsDownloadBusy = false;
            IsSearchingDownloads = false;
            if (ReferenceEquals(_downloadStop, stop))
            {
                _downloadStop = null;
                stop.Dispose();
            }
        }

        /// <summary>True when yt-dlp's error points at a YouTube sign-in / bot-check or cookie problem.</summary>
        internal static bool IsYtDlpCookieBlock(string? message)
        {
            var text = message ?? string.Empty;
            return text.Contains("not a bot", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("Sign in to confirm", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("--cookies", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("cookies-from-browser", StringComparison.OrdinalIgnoreCase);
        }

        internal static string FriendlyDownloadError(Exception ex, bool cookiesEnabled = false)
        {
            var message = ex.Message ?? string.Empty;
            if (message.Contains("yt-dlp wasn't found", StringComparison.OrdinalIgnoreCase))
                return message;
            var cookieBlocked = IsYtDlpCookieBlock(message);
            if (!cookieBlocked
                && (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("getaddrinfo", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("Connection", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("urlopen error", StringComparison.OrdinalIgnoreCase)))
                return "No connection — check your network and try again.";
            if (cookieBlocked)
            {
                message = message.Length <= 300 ? message : message.Substring(0, 300);
                return message + (cookiesEnabled
                    ? " Your saved cookies may have expired — click Set up cookies in the Cookie section to add a fresh export."
                    : " You can work around this with your own cookies — click Set up cookies in the Cookie section.");
            }
            return string.IsNullOrWhiteSpace(message)
                ? "That didn't work. Try again in a moment."
                : message;
        }
    }
}
