using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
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
        private bool _isYtDlpAvailable;
        private string _downloadStatusText = string.Empty;
        private double _downloadProgressPercent;
        private string? _lastDownloadedFile;

        public ObservableCollection<DownloadResultItem> DownloadResults { get; } = new();

        /// <summary>The file saved by the last finished download, or null before one completes.</summary>
        public string? LastDownloadedFile
        {
            get => _lastDownloadedFile;
            private set
            {
                if (SetProperty(ref _lastDownloadedFile, value))
                {
                    OnPropertyChanged(nameof(HasDownloadedFile));
                    OpenDownloadedFolderCommand?.RaiseCanExecuteChanged();
                    PlayDownloadedCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public bool HasDownloadedFile => !string.IsNullOrWhiteSpace(_lastDownloadedFile) && File.Exists(_lastDownloadedFile);

        private bool DownloadedTrackInLibrary()
            => !string.IsNullOrWhiteSpace(_lastDownloadedFile)
               && _allTracks.Any(t => t.FilePath.Equals(_lastDownloadedFile, StringComparison.OrdinalIgnoreCase));

        private void PlayDownloaded()
        {
            var file = _lastDownloadedFile;
            if (string.IsNullOrWhiteSpace(file))
                return;
            var track = _allTracks.FirstOrDefault(t => t.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase));
            if (track == null)
            {
                StatusMessage = "That download is outside your music folder, so it is not in the library yet.";
                return;
            }
            PlayList(new[] { track }, 0, shuffle: false);
        }

        private void OpenDownloadedFolder()
        {
            var file = _lastDownloadedFile;
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            }
            catch { }
        }

        private void OpenToolsFolder()
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Needle", "tools");
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch { }
        }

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

        public string SearchButtonText => MatchesHttpUrl(_downloadQuery) ? "Download link" : "Search";

        public DownloadResultItem? SelectedDownloadResult
        {
            get => _selectedDownloadResult;
            set
            {
                if (SetProperty(ref _selectedDownloadResult, value))
                    DownloadSelectedCommand?.RaiseCanExecuteChanged();
            }
        }

        public bool IsDownloadBusy
        {
            get => _isDownloadBusy;
            private set
            {
                if (SetProperty(ref _isDownloadBusy, value))
                {
                    SearchDownloadsCommand?.RaiseCanExecuteChanged();
                    DownloadSelectedCommand?.RaiseCanExecuteChanged();
                    CancelDownloadCommand?.RaiseCanExecuteChanged();
                }
            }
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
            return !IsDownloadBusy && query.Length >= 2;
        }

        private async Task SearchDownloadsAsync()
        {
            if (IsDownloadBusy)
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

            var stop = BeginDownloadOperation();
            DownloadResults.Clear();
            SelectedDownloadResult = null;
            DownloadProgressPercent = 0;
            DownloadStatusText = "Searching…";
            try
            {
                var results = await service.SearchAsync(query, _settings.ProxyAddress, stop.Token);
                foreach (var result in results)
                    DownloadResults.Add(result);
                SelectedDownloadResult = DownloadResults.FirstOrDefault();
                DownloadStatusText = results.Count == 0
                    ? "No results for that search. Try the song and artist, or paste a link."
                    : $"{results.Count} result{(results.Count == 1 ? "" : "s")} — pick one and press Download, or double-click a result.";
                if (results.Count > 0)
                    _ = LoadThumbnailsAsync(results);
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
            if (IsDownloadBusy || selected == null)
                return;
            await StartDownloadAsync(selected.Url, selected);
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
            LastDownloadedFile = null;
            string? savedFile = null;
            try
            {
                var progress = new Progress<double>(value => DownloadProgressPercent = value);
                var status = new Progress<string>(text => DownloadStatusText = text);
                savedFile = await service.DownloadAsync(url, folder, _settings.ProxyAddress, stop.Token, progress, status);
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
            LastDownloadedFile = savedFile;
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

        /// <summary>yt-dlp files usually carry no tags, so title/artist come from the search
        /// result when the scanned tags look generated from the file name.</summary>
        private void ApplyDownloadedTags(string savedFile, DownloadResultItem? candidate)
        {
            if (candidate == null)
                return;
            var track = _allTracks.FirstOrDefault(t =>
                t.FilePath.Equals(savedFile, StringComparison.OrdinalIgnoreCase));
            if (track == null)
                return;

            var stem = Path.GetFileNameWithoutExtension(savedFile);
            var titleLooksGenerated = track.Title.Equals(stem, StringComparison.OrdinalIgnoreCase)
                                      || (!string.IsNullOrEmpty(candidate.Id)
                                          && track.Title.Contains('[' + candidate.Id + ']', StringComparison.OrdinalIgnoreCase));
            var artistLooksGenerated = IsMissing(track.Artist)
                                       || track.Artist.Equals(stem, StringComparison.OrdinalIgnoreCase);
            if (!titleLooksGenerated && !artistLooksGenerated)
                return;

            _overrides.TryGetValue(track.FilePath, out var existing);
            var title = titleLooksGenerated ? candidate.Title : existing?.Title;
            var artist = artistLooksGenerated && !string.IsNullOrWhiteSpace(candidate.Artist)
                ? candidate.Artist
                : existing?.Artist;
            if (title == null && artist == null)
                return;

            try
            {
                _db.SaveOverride(track.FilePath, new DatabaseService.Override(title, artist, existing?.Album));
                _overrides = _db.GetOverrides();
                ApplyMetadata();
                RebuildGroups();
                RefreshDisplayedTracks();
            }
            catch { }
        }

        /// <summary>Loads small preview pictures for search results; failures simply leave the placeholder.</summary>
        private static async Task LoadThumbnailsAsync(IReadOnlyList<DownloadResultItem> results)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Needle/1.0");
            await Task.WhenAll(results.Where(r => !string.IsNullOrWhiteSpace(r.ThumbnailUrl)).Select(async result =>
            {
                try
                {
                    var bytes = await http.GetByteArrayAsync(result.ThumbnailUrl);
                    using var stream = new MemoryStream(bytes);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 176;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    result.Thumbnail = image;
                }
                catch { }
            }));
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

        private CancellationTokenSource BeginDownloadOperation()
        {
            _downloadStop?.Dispose();
            var stop = new CancellationTokenSource();
            _downloadStop = stop;
            IsDownloadBusy = true;
            return stop;
        }

        private void EndDownloadOperation(CancellationTokenSource stop)
        {
            IsDownloadBusy = false;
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
