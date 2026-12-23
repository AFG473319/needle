using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        private string _downloadQuery = string.Empty;
        private DownloadResultItem? _selectedDownloadResult;
        private bool _isDownloadBusy;
        private bool _isSearchingDownloads;
        private bool _isYtDlpAvailable;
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
            DownloadResults.Clear();
            SelectedDownloadResult = null;
            DownloadProgressPercent = 0;
            DownloadStatusText = string.Empty;
            try
            {
                var results = await service.SearchAsync(query, _settings.ProxyAddress, stop.Token);
                foreach (var result in results)
                    DownloadResults.Add(result);
                SelectedDownloadResult = DownloadResults.FirstOrDefault();
                DownloadStatusText = results.Count == 0
                    ? "No results for that search. Try the song and artist, or paste a link."
                    : $"{results.Count} result{(results.Count == 1 ? "" : "s")} — pick one and press Download.";
            }
            catch (OperationCanceledException)
            {
                DownloadStatusText = "Search stopped.";
            }
            catch (Exception ex)
            {
                DownloadStatusText = FriendlyDownloadError(ex);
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
                savedFile = await service.DownloadAsync(url, folder, _settings.ProxyAddress, stop.Token, progress, status);
                if (savedFile != null)
                    savedFile = DownloadService.GiveCleanFileName(savedFile, candidate?.Artist, candidate?.Title);
            }
            catch (OperationCanceledException)
            {
                DownloadStatusText = "Download stopped. Any partial file was left in the folder.";
                return;
            }
            catch (Exception ex)
            {
                DownloadStatusText = FriendlyDownloadError(ex);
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

        /// <summary>yt-dlp audio often carries no clean tags (or a raw video title), so the library
        /// gets clean title/artist overrides in SQLite while the audio file itself is left untouched.
        /// Pasted-link downloads without a search item derive them from the cleaned title/filename.</summary>
        private void ApplyDownloadedTags(string savedFile, DownloadResultItem? candidate)
        {
            var track = _allTracks.FirstOrDefault(t =>
                t.FilePath.Equals(savedFile, StringComparison.OrdinalIgnoreCase));
            if (track == null)
                return;

            string cleanTitle;
            string cleanArtist;
            if (candidate != null)
            {
                cleanTitle = DownloadService.CleanResultTitle(candidate.Title);
                cleanArtist = DownloadService.CleanChannelName(candidate.Artist);
            }
            else
            {
                var fromTag = MetadataCleanerService.CleanArtistAndTitle(track.Title, track.Artist);
                if (MetadataCleanerService.IsUnknownArtist(fromTag.Artist) || fromTag.Title.Length == 0)
                {
                    fromTag = MetadataCleanerService.CleanArtistAndTitle(
                        Path.GetFileNameWithoutExtension(savedFile), fromTag.Artist);
                }
                cleanTitle = fromTag.Title;
                cleanArtist = MetadataCleanerService.IsUnknownArtist(fromTag.Artist) ? string.Empty : fromTag.Artist;
            }

            if (cleanTitle.Length == 0)
                cleanTitle = MetadataCleanerService.StripVideoAndNoise(Path.GetFileNameWithoutExtension(savedFile));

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
            catch { }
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

        private static string FriendlyDownloadError(Exception ex)
        {
            var message = ex.Message ?? string.Empty;
            if (message.Contains("yt-dlp wasn't found", StringComparison.OrdinalIgnoreCase))
                return message;
            if (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase)
                || message.Contains("getaddrinfo", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Connection", StringComparison.OrdinalIgnoreCase)
                || message.Contains("urlopen error", StringComparison.OrdinalIgnoreCase))
                return "No connection — check your network and try again.";
            return string.IsNullOrWhiteSpace(message)
                ? "That didn't work. Try again in a moment."
                : message;
        }
    }
}
