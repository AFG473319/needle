using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;

namespace Needle.Services
{
    public sealed class LibraryScannerService : IDisposable
    {
        public static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg"
        };

        private readonly DatabaseService _db;
        private readonly ArtworkService _artwork;
        private FileSystemWatcher? _watcher;
        private Timer? _debounceTimer;
        private readonly object _watcherLock = new object();
        private string? _watchedFolder;
        private int _scanning;
        private volatile bool _disposed;

        public event EventHandler? LibraryChanged;

        public bool IsScanning => Volatile.Read(ref _scanning) == 1;

        public bool IsWatching => _watcher != null;

        public LibraryScannerService(DatabaseService db, ArtworkService artwork)
        {
            _db = db;
            _artwork = artwork;
        }

        public async Task<(int Added, int Updated, int Removed, bool Complete, Dictionary<string, string> AdoptedPaths)> ScanFolderAsync(string rootFolder, CancellationToken cancellationToken = default)
        {
            if (_disposed)
                return (0, 0, 0, true, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
                return (0, 0, 0, true, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

            if (Interlocked.Exchange(ref _scanning, 1) == 1)
                return (0, 0, 0, false, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

            try
            {
                return await Task.Run(() =>
                {
                    using var background = BackgroundPriority.Lower();
                    // Tag IDs are new: re-read each folder once so existing files gain them without being touched.
                    var backfillKey = "tag_ids_backfill_v1:" + rootFolder.TrimEnd('\\', '/').ToLowerInvariant();
                    var refreshIds = _db.GetSettingValue(backfillKey) != "1";
                    var existing = _db.GetExistingTrackIndex();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var toUpsert = new List<Track>();
                    int added = 0;
                    int updated = 0;
                    var anyTagsFailed = false;

                    var (files, complete) = EnumerateAudioFilesSafe(rootFolder);
                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        FileInfo fi;
                        try
                        {
                            fi = new FileInfo(file);
                            // FileInfo.Exists is false on IO/share errors too: treat an unreadable
                            // file as an incomplete scan so the removal pass cannot mass-delete
                            // the library when a drive or share drops out mid-scan.
                            if (!fi.Exists)
                            {
                                complete = false;
                                continue;
                            }
                        }
                        catch
                        {
                            complete = false;
                            continue;
                        }
                        seen.Add(file);

                        var modifiedUtc = fi.LastWriteTimeUtc;
                        if (existing.TryGetValue(file, out var prev))
                        {
                            bool unchanged = Math.Abs((modifiedUtc - prev.LastModifiedUtc).TotalSeconds) < 1
                                             && prev.FileSize == fi.Length
                                             && (prev.ArtworkPath == null || File.Exists(prev.ArtworkPath))
                                             // A cover.jpg dropped into the folder gives a track without art its cover.
                                             && (prev.ArtworkPath != null || ArtworkService.FindFolderArtwork(Path.GetDirectoryName(file)) == null);
                            if (unchanged && !refreshIds)
                            {
                                if (!string.Equals(prev.FilePath, file, StringComparison.Ordinal))
                                    _db.UpdateTrackPathCasing(prev.Id, prev.FilePath, file);
                                continue;
                            }
                            updated++;
                        }
                        else
                        {
                            added++;
                        }

                        var track = ReadMetadata(file, fi, modifiedUtc, out var tagsRead);
                        if (!tagsRead)
                            anyTagsFailed = true;
                        if (!tagsRead && existing.TryGetValue(file, out var prevTrack))
                        {
                            if (!string.Equals(prevTrack.FilePath, file, StringComparison.Ordinal))
                                _db.UpdateTrackPathCasing(prevTrack.Id, prevTrack.FilePath, file);
                            continue;
                        }
                        toUpsert.Add(track);

                        if (toUpsert.Count >= 100)
                        {
                            _db.UpsertTracks(toUpsert);
                            toUpsert.Clear();
                        }
                    }

                    if (toUpsert.Count > 0)
                        _db.UpsertTracks(toUpsert);

                    var removedCount = 0;
                    var adoptedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (complete)
                    {
                        var rootPrefix = Path.GetFullPath(rootFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                        var removedPaths = existing.Keys
                            .Where(p => p.Replace('/', '\\').StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && !seen.Contains(p))
                            .ToList();

                        if (removedPaths.Count > 0)
                        {
                            // A sync client staging files, a cross-volume move or a briefly
                            // unavailable drive/mount point can make files look gone for a
                            // moment. Never delete rows for paths that may still be there.
                            if (!Directory.Exists(rootFolder))
                            {
                                complete = false;
                            }
                            else
                            {
                                if (files.Count == 0)
                                {
                                    // The root still exists but enumerates empty while rows exist:
                                    // re-check once before treating the whole library as deleted.
                                    Thread.Sleep(750);
                                    var (retryFiles, retryComplete) = EnumerateAudioFilesSafe(rootFolder);
                                    if (!retryComplete || retryFiles.Count > 0)
                                        complete = false;
                                }
                                if (complete)
                                {
                                    Thread.Sleep(750);
                                    if (!Directory.Exists(rootFolder) || removedPaths.Any(File.Exists))
                                        complete = false;
                                }
                            }

                            if (complete)
                            {
                                // Keep a fresh snapshot before any destructive removal so the
                                // rows (with favorites, plays and overrides) can be restored.
                                if (!_db.BackupNow("pre-removal"))
                                {
                                    complete = false;
                                }
                                else
                                {
                                    adoptedPaths = _db.AdoptRenamedTracks(removedPaths);
                                    _db.DeleteTracksByPaths(removedPaths);
                                    removedCount = removedPaths.Count;
                                }
                            }
                        }
                    }

                    if (refreshIds && complete && !anyTagsFailed)
                        _db.SetSettingValue(backfillKey, "1");

                    return (added, updated, removedCount, complete, adoptedPaths);
                }, cancellationToken);
            }
            finally
            {
                Interlocked.Exchange(ref _scanning, 0);
            }
        }

        /// <summary>Reads one file's raw tags and cover from disk for a targeted database refresh
        /// after an explicit file edit, without scanning or adopting anything else in the folder.</summary>
        public Track? ReadTrackFromDisk(string filePath)
        {
            try
            {
                if (_disposed || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    return null;
                var fi = new FileInfo(filePath);
                return ReadMetadata(filePath, fi, fi.LastWriteTimeUtc, out _);
            }
            catch
            {
                return null;
            }
        }

        public void ConfigureWatcher(string? folder, bool enabled)
        {
            if (_disposed)
                return;
            StopWatcher();
            if (!enabled || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return;

            try
            {
                _watchedFolder = folder;
                _watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };

                _watcher.Created += OnFileSystemEvent;
                _watcher.Deleted += OnFileSystemEvent;
                _watcher.Renamed += OnRenamedEvent;
                _watcher.Changed += OnFileSystemEvent;
                _watcher.Error += (_, _) => ScheduleChangeNotification();
            }
            catch
            {
                StopWatcher();
            }
        }

        public void StopWatcher()
        {
            lock (_watcherLock)
            {
                _debounceTimer?.Dispose();
                _debounceTimer = null;
            }
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFileSystemEvent;
                _watcher.Deleted -= OnFileSystemEvent;
                _watcher.Renamed -= OnRenamedEvent;
                _watcher.Changed -= OnFileSystemEvent;
                _watcher.Dispose();
                _watcher = null;
            }
            _watchedFolder = null;
        }

        private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
        {
            if (IsRelevantPath(e.FullPath))
                ScheduleChangeNotification();
        }

        private void OnRenamedEvent(object sender, RenamedEventArgs e)
        {
            if (IsRelevantPath(e.OldFullPath) || IsRelevantPath(e.FullPath))
                ScheduleChangeNotification();
        }

        private static bool IsRelevantPath(string path)
        {
            var ext = Path.GetExtension(path);
            return SupportedExtensions.Contains(ext)
                || string.IsNullOrEmpty(ext)
                || ext.Equals(".lrc", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
        }

        private void ScheduleChangeNotification()
        {
            if (_disposed)
                return;
            lock (_watcherLock)
            {
                if (_disposed)
                    return;
                _debounceTimer?.Dispose();
                var folder = _watchedFolder;
                _debounceTimer = new Timer(_ =>
                {
                    if (!_disposed && !string.IsNullOrEmpty(folder))
                    {
                        try { LibraryChanged?.Invoke(this, EventArgs.Empty); } catch { }
                    }
                }, null, 1500, Timeout.Infinite);
            }
        }

        private Track ReadMetadata(string filePath, FileInfo fi, DateTime modifiedUtc, out bool tagsRead)
        {
            var folder = Path.GetDirectoryName(filePath) ?? string.Empty;
            var fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
            string title = fallbackTitle;
            string artist = "Unknown Artist";
            string album = string.Empty;
            int trackNumber = 0;
            double durationSeconds = 0;
            string? artworkPath = null;
            string isrc = string.Empty;
            string recordingId = string.Empty;
            string releaseId = string.Empty;

            tagsRead = false;
            try
            {
                using var tagFile = TagLib.File.Create(filePath);
                var tag = tagFile.Tag;

                if (!string.IsNullOrWhiteSpace(tag.Title))
                    title = tag.Title.Trim();

                if (!string.IsNullOrWhiteSpace(tag.FirstPerformer))
                    artist = tag.FirstPerformer.Trim();
                else if (!string.IsNullOrWhiteSpace(tag.FirstAlbumArtist))
                    artist = tag.FirstAlbumArtist.Trim();

                if (!string.IsNullOrWhiteSpace(tag.Album))
                    album = tag.Album.Trim();

                trackNumber = (int)tag.Track;
                durationSeconds = tagFile.Properties?.Duration.TotalSeconds ?? 0;
                isrc = SafeTag(() => tag.ISRC);
                recordingId = SafeTag(() => tag.MusicBrainzTrackId);
                releaseId = SafeTag(() => tag.MusicBrainzReleaseId);
                tagsRead = true;
                artworkPath = _artwork.ResolveAndCacheArtwork(filePath, tagFile);
            }
            catch
            {
                // Fall back to filename metadata and folder cover image if tags fail.
                artworkPath = ArtworkService.FindFolderArtwork(folder);
            }

            return new Track
            {
                FilePath = filePath,
                Title = title,
                Artist = artist,
                Album = album,
                FolderPath = folder,
                TrackNumber = trackNumber,
                DurationSeconds = durationSeconds,
                Isrc = isrc,
                MusicBrainzRecordingId = recordingId,
                MusicBrainzReleaseId = releaseId,
                FileSize = fi.Length,
                LastModifiedUtc = modifiedUtc,
                DateAddedUtc = DateTime.UtcNow,
                ArtworkPath = artworkPath
            };
        }

        private static string SafeTag(Func<string?> read)
        {
            try { return read()?.Trim() ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static (List<string> Files, bool Complete) EnumerateAudioFilesSafe(string root)
        {
            var files = new List<string>();
            var complete = true;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(Path.GetFullPath(root));
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!visited.Add(CanonicalPath(current)))
                    continue;

                List<string> subDirs;
                List<string> dirFiles;
                try { subDirs = Directory.EnumerateDirectories(current).ToList(); }
                catch { complete = false; subDirs = new List<string>(); }
                try { dirFiles = Directory.EnumerateFiles(current).ToList(); }
                catch { complete = false; dirFiles = new List<string>(); }

                foreach (var dir in subDirs)
                    stack.Push(dir);

                foreach (var file in dirFiles)
                {
                    if (SupportedExtensions.Contains(Path.GetExtension(file)))
                        files.Add(file);
                }
            }

            return (files, complete);
        }

        private static string CanonicalPath(string path)
        {
            try
            {
                var final = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                return final?.FullName ?? path;
            }
            catch
            {
                return path;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            StopWatcher();
        }
    }
}
