using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    /// <summary>How a track looks in the app: its raw tag, an override if there is one, else the cleaned tag.</summary>
    public partial class MainViewModel
    {
        private readonly MetadataCleanerService _cleaner = new();
        private Dictionary<string, DatabaseService.Override> _overrides = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Title, string Artist, string Album)> _rawTags = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _rawTrackNumbers = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string?> _rawArtworkPaths = new(StringComparer.OrdinalIgnoreCase);

        public bool CleanMetadata
        {
            get => _settings.CleanMetadata;
            set
            {
                if (_settings.CleanMetadata == value) return;
                _settings.CleanMetadata = value;
                SaveSettingsSafe();
                OnPropertyChanged();
                RecleanLibrary();
            }
        }

        /// <summary>Proxy used only for online lookups, e.g. http://127.0.0.1:8080 or socks5://127.0.0.1:1080. Empty means the system default.</summary>
        public string ProxyAddress
        {
            get => _settings.ProxyAddress;
            set
            {
                var address = (value ?? string.Empty).Trim();
                if (_settings.ProxyAddress == address) return;
                _settings.ProxyAddress = address;
                SaveSettingsSafe();
                OnPropertyChanged();
                StatusMessage = address.Length > 0 && !OnlineMetadataService.IsValidProxyAddress(address)
                    ? "That proxy address isn't recognised; online lookups will use the system default."
                    : string.Empty;
            }
        }

        /// <summary>Extra site names or notes to strip, one per line.</summary>
        public string WatermarkBlocklist
        {
            get => _settings.WatermarkBlocklist;
            set
            {
                if (_settings.WatermarkBlocklist == value) return;
                _settings.WatermarkBlocklist = value;
                SaveSettingsSafe();
                OnPropertyChanged();
            }
        }

        /// <summary>The tags currently shown for a track, before any edit dialog changes them.</summary>
        public DatabaseService.Override EffectiveTags(Track t) => new(t.Title, t.Artist, t.Album);

        private void ApplyMetadata()
        {
            _overrides = _db.GetOverrides();
            var words = MetadataCleanerService.ParseBlocklist(_settings.WatermarkBlocklist)
                .OrderByDescending(w => w.Length).ToArray();
            var clean = _settings.CleanMetadata;

            foreach (var t in _allTracks)
            {
                if (!_rawTags.TryGetValue(t.FilePath, out var raw))
                    continue;

                _overrides.TryGetValue(t.FilePath, out var ov);

                string title, artist, album;
                if (!clean)
                {
                    title = raw.Title;
                    artist = raw.Artist;
                    album = raw.Album;
                }
                else
                {
                    var (cleanedTitle, cleanedArtist) = _cleaner.CleanTitle(raw.Title, raw.Artist, t.FilePath, words);
                    title = cleanedTitle;
                    artist = _cleaner.CleanName(cleanedArtist, words);
                    album = _cleaner.CleanAlbum(raw.Album, words);
                }

                t.Title = ov?.Title ?? title;
                t.Artist = ov?.Artist ?? artist;
                t.Album = ov?.Album ?? album;

                // Explicitly cleared overrides match how an empty tag reads back from disk.
                if (ov?.Title != null && string.IsNullOrWhiteSpace(t.Title))
                    t.Title = System.IO.Path.GetFileNameWithoutExtension(t.FilePath);
                if (ov?.Artist != null && string.IsNullOrWhiteSpace(ov.Artist))
                    t.Artist = "Unknown Artist";
                if (ov?.Album != null && string.IsNullOrWhiteSpace(ov.Album))
                    t.Album = "Unknown Album";

                t.TrackNumber = ov?.TrackNumber ?? (_rawTrackNumbers.TryGetValue(t.FilePath, out var rawNum) ? rawNum : t.TrackNumber);
                var rawArt = _rawArtworkPaths.TryGetValue(t.FilePath, out var art) ? art : t.ArtworkPath;
                var effectiveArt = ov?.CoverPath != null ? (ov.CoverPath.Length > 0 ? ov.CoverPath : null) : rawArt;
                if (!string.Equals(t.ArtworkPath, effectiveArt, StringComparison.OrdinalIgnoreCase))
                {
                    t.ArtworkPath = effectiveArt;
                    try { t.Thumbnail = _artwork.LoadImage(effectiveArt, 96); } catch { }
                }
            }

            OnPropertyChanged(nameof(MissingInfoText));
            NotifyCurrentTrackChanged();
        }

        /// <summary>Tracks loaded from the database elsewhere (playlists, queue) are swapped for the library's copies, which carry the effective tags.</summary>
        private List<Track> WithEffectiveTags(IEnumerable<Track> tracks)
            => tracks.Select(t => _allTracks.FirstOrDefault(l => l.FilePath.Equals(t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t).ToList();

        public RelayCommand RecleanCommand { get; private set; } = null!;
        public RelayCommand FillAlbumsOnlineCommand { get; private set; } = null!;
        public RelayCommand ApplyLibraryToFilesCommand { get; private set; } = null!;

        private string _blocklistDraft = string.Empty;
        /// <summary>Settings binds on LostFocus, so a draft is kept even if the page is left without pressing Re-check.</summary>
        public string BlocklistDraft
        {
            get => _blocklistDraft;
            set
            {
                var text = value ?? string.Empty;
                if (_blocklistDraft == text) return;
                _blocklistDraft = text;
                _settings.WatermarkBlocklist = text;
                SaveSettingsSafe();
                OnPropertyChanged();
            }
        }

        private void InitMetadataCommands()
        {
            _blocklistDraft = _settings.WatermarkBlocklist;
            FillAlbumsOnlineCommand = new RelayCommand(() => FillAlbumsOnline(_allTracks.Where(NeedsInfo).ToList()));
            ApplyLibraryToFilesCommand = new RelayCommand(() => OpenApplyToFiles(_allTracks.ToList(), wholeLibrary: true));
            RecleanCommand = new RelayCommand(() =>
            {
                WatermarkBlocklist = (_blocklistDraft ?? string.Empty).Trim();
                _overrides = _db.GetOverrides();
                RecleanLibrary();
                StatusMessage = "Library re-checked.";
            });
        }

        private void RecleanLibrary()
        {
            ApplyMetadata();
            RebuildGroups();
            RefreshDisplayedTracks();
            RefreshHome();
            UpdatePlaylistCovers();
        }

        /// <summary>Opens the bulk confirm dialog, then copies the library's effective tags and
        /// cover art (and optional renames) onto the original files for many tracks at once.</summary>
        public async void OpenApplyToFiles(IReadOnlyList<Track> tracks, bool wholeLibrary = false)
        {
            if (tracks == null || tracks.Count == 0)
            {
                StatusMessage = "There are no tracks to write.";
                return;
            }
            var live = tracks
                .Select(t => _allTracks.FirstOrDefault(x => x.Id == t.Id) ?? _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)))
                .Where(t => t != null).Cast<Track>()
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (live.Count == 0) return;

            var dialog = new Views.ApplyToFilesDialog(live.Count, wholeLibrary, live);
            if (Application.Current?.MainWindow is Window owner) dialog.Owner = owner;
            if (dialog.ShowDialog() != true) return;

            try
            {
                await ApplyLibraryInfoToFilesAsync(live, dialog.WriteTags, dialog.WriteCovers, dialog.RenamePattern);
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't finish writing to files: " + ShortReason(ex.Message);
            }
        }

        private async Task ApplyLibraryInfoToFilesAsync(IReadOnlyList<Track> tracks, bool writeTags, bool writeCovers, string? renamePattern)
        {
            // Prepare each distinct cover once (many tracks share an album cover).
            var coverCache = new Dictionary<string, (byte[]? Bytes, string? Path)>(StringComparer.OrdinalIgnoreCase);
            if (writeCovers)
            {
                var distinct = tracks.Select(t => t.ArtworkPath).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var src in distinct)
                {
                    var prepared = await Task.Run(() =>
                    {
                        var bytes = TrackFileEditorService.PrepareCoverJpeg(src);
                        var path = bytes != null ? TrackFileEditorService.CacheCoverJpeg(bytes, _db.ArtworkCacheDirectory) : null;
                        return (bytes, path);
                    });
                    coverCache[src!] = prepared;
                }
            }

            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plans = new List<(Track Live, TrackFileEditorService.TagEdit Edit, string? Target)>();
            foreach (var t in tracks)
            {
                byte[]? coverBytes = null;
                string? coverPath = null;
                if (writeCovers && !string.IsNullOrEmpty(t.ArtworkPath) && coverCache.TryGetValue(t.ArtworkPath!, out var prep))
                {
                    coverBytes = prep.Bytes;
                    coverPath = prep.Path;
                }
                var edit = new TrackFileEditorService.TagEdit(
                    writeTags ? t.Title : null,
                    writeTags ? t.Artist : null,
                    writeTags ? t.Album : null,
                    writeTags ? t.TrackNumber : null,
                    coverBytes,
                    RemoveCover: false);

                string? target = null;
                if (!string.IsNullOrEmpty(renamePattern))
                {
                    var dir = System.IO.Path.GetDirectoryName(t.FilePath) ?? string.Empty;
                    var ext = System.IO.Path.GetExtension(t.FilePath);
                    var stem = TrackFileEditorService.BuildFileStem(renamePattern, t.Title, t.Artist, t.TrackNumber);
                    var candidate = TrackFileEditorService.ResolveCollisionFreeTarget(dir, stem, ext, t.FilePath, reserved);
                    if (!string.Equals(candidate, t.FilePath, StringComparison.Ordinal))
                        target = candidate;
                }

                if (TrackFileEditorService.HasAnyTagChange(edit) || target != null)
                    plans.Add((t, edit, target));
                // Remember the cover cache path for the DB artwork update below.
                if (coverPath != null) _applyCoverPaths[t.FilePath] = coverPath;
            }

            if (plans.Count == 0)
            {
                StatusMessage = "Nothing to write — the files already match the library.";
                return;
            }

            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var renamedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var wrote = 0; var renamed = 0; var failed = 0; var skipped = 0; var covers = 0;
            string? firstError = null;
            StatusMessage = $"Writing library info to {plans.Count} file(s)…";

            await Task.Run(() =>
            {
                foreach (var (live, edit, target) in plans)
                {
                    var path = live.FilePath;
                    try
                    {
                        if (TrackFileEditorService.HasAnyTagChange(edit))
                        {
                            if (playingPath != null && string.Equals(path, playingPath, StringComparison.OrdinalIgnoreCase))
                            {
                                skipped++;
                            }
                            else
                            {
                                var (ok, error) = TrackFileEditorService.WriteTags(path, edit);
                                if (ok)
                                {
                                    wrote++;
                                    if (edit.CoverJpegBytes != null) covers++;
                                    _db.ClearOverrideFields(path, edit.Title != null, edit.Artist != null, edit.Album != null);
                                    if (edit.CoverJpegBytes != null && _applyCoverPaths.TryGetValue(path, out var cp))
                                        _db.SetArtworkPath(path, cp);
                                }
                                else { failed++; firstError ??= error; }
                            }
                        }
                        if (target != null)
                        {
                            var (ok, newPath, error) = TrackFileEditorService.RenameOnDisk(path, target);
                            if (ok)
                            {
                                _db.UpdateTrackPathCasing(live.Id, path, newPath);
                                if (!string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase)) renamedMap[path] = newPath;
                                renamed++;
                            }
                            else { failed++; firstError ??= error; }
                        }
                    }
                    catch (Exception ex) { failed++; firstError ??= ex.Message; }
                }
            });

            _applyCoverPaths.Clear();
            _overrides = _db.GetOverrides();
            await ReloadAfterDirectFileEditsAsync(renamedMap, rescanDisk: wrote > 0 || renamed > 0);
            RebuildGroups();
            RefreshDisplayedTracks();
            RefreshHome();
            UpdatePlaylistCovers();
            RefreshCurrentTrackAfterEdit();

            var parts = new List<string>();
            if (wrote > 0) parts.Add($"tags written to {wrote} file(s)");
            if (covers > 0) parts.Add($"covers embedded in {covers} file(s)");
            if (renamed > 0) parts.Add($"renamed {renamed} file(s)");
            var summary = parts.Count > 0
                ? char.ToUpperInvariant(string.Join(", ", parts)[0]) + string.Join(", ", parts)[1..] + "."
                : "No files were changed.";
            if (skipped > 0) summary += $" {skipped} playing file(s) left for later.";
            if (failed > 0) summary += $" {failed} failed" + (string.IsNullOrWhiteSpace(firstError) ? "." : $" ({ShortReason(firstError)}).");
            StatusMessage = summary;
        }

        private readonly Dictionary<string, string> _applyCoverPaths = new(StringComparer.OrdinalIgnoreCase);

        public async void EditTracks(IReadOnlyList<Track> tracks)
        {
            if (tracks == null || tracks.Count == 0) return;
            var liveTracks = tracks
                .Select(original => _allTracks.FirstOrDefault(x => x.Id == original.Id)
                                    ?? _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, original.FilePath, StringComparison.OrdinalIgnoreCase)))
                .Where(t => t != null)
                .Cast<Track>()
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (liveTracks.Count == 0)
                return;

            var first = liveTracks[0];
            var one = liveTracks.Count == 1;
            var commonArtist = one || liveTracks.All(t => string.Equals(t.Artist, first.Artist, StringComparison.OrdinalIgnoreCase))
                ? first.Artist : string.Empty;
            var commonAlbum = one || liveTracks.All(t => string.Equals(t.Album, first.Album, StringComparison.OrdinalIgnoreCase))
                ? first.Album : string.Empty;
            var commonArtwork = one || liveTracks.All(t => string.Equals(t.ArtworkPath, first.ArtworkPath, StringComparison.OrdinalIgnoreCase))
                ? first.ArtworkPath : null;

            _deferredOnlineLookup = null;
            var dialog = new Views.EditDialog(
                one ? "Edit song info" : $"Edit info & cover for {liveTracks.Count} songs",
                one ? first.Title : null, commonArtist, commonAlbum,
                first.TrackNumber, commonArtwork, liveTracks);
            if (Application.Current?.MainWindow is Window mainWindow)
                dialog.Owner = mainWindow;
            dialog.OnlineRequested += () => LookUpOnline(dialog, liveTracks);
            var accepted = dialog.ShowDialog() == true;
            var deferred = _deferredOnlineLookup;
            _deferredOnlineLookup = null;

            // A multi-track lookup is library-wide and modeless. Starting it here would leave it
            // behind this modal dialog, so open it only after the dialog has closed.
            if (deferred != null)
            {
                if (accepted && dialog.Choice != null)
                    await ApplyEditResultAsync(liveTracks, dialog.Choice);
                if (accepted)
                    FillAlbumsOnline(deferred);
                return;
            }

            if (!accepted || dialog.Choice == null)
                return;

            try
            {
                await ApplyEditResultAsync(liveTracks, dialog.Choice);
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't finish saving: " + ShortReason(ex.Message);
            }
        }

        private async Task ApplyEditResultAsync(IReadOnlyList<Track> tracks, Views.EditDialog.Outcome result)
        {
            if (result.Reset)
            {
                foreach (var original in tracks)
                {
                    var live = _allTracks.FirstOrDefault(x => x.Id == original.Id);
                    if (live != null)
                    {
                        try { _db.SaveOverride(live.FilePath, null); } catch { }
                    }
                }
                _overrides = _db.GetOverrides();
                RecleanLibrary();
                RebuildGroups();
                RefreshDisplayedTracks();
                RefreshHome();
                OnPropertyChanged(nameof(PageTitle));
                NotifyCurrentTrackChanged();
                StatusMessage = "Cleared library-only overrides. Files on disk are unchanged.";
                return;
            }

            var writeToFiles = result.WriteToFiles;
            byte[]? coverJpeg = null;
            string? coverCachePath = null;
            if (result.CoverImagePath != null)
            {
                coverJpeg = await Task.Run(() => TrackFileEditorService.PrepareCoverJpeg(result.CoverImagePath));
                coverCachePath = coverJpeg != null
                    ? TrackFileEditorService.CacheCoverJpeg(coverJpeg, _db.ArtworkCacheDirectory) ?? result.CoverImagePath
                    : result.CoverImagePath;
            }

            var tagEditTemplate = new TrackFileEditorService.TagEdit(
                result.Title, result.Artist, result.Album, result.TrackNumber,
                coverJpeg, result.RemoveCover);
            var hasTagEdit = TrackFileEditorService.HasAnyTagChange(tagEditTemplate);

            // Plan renames up front with a shared reservation set so no two tracks can target
            // the same path and no rename ever overwrites an existing file.
            var plannedTargets = new Dictionary<Track, string>();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (writeToFiles && !string.IsNullOrEmpty(result.RenamePattern))
            {
                foreach (var original in tracks)
                {
                    var live = _allTracks.FirstOrDefault(x => x.Id == original.Id) ?? original;
                    var currentPath = live.FilePath;
                    var dir = System.IO.Path.GetDirectoryName(currentPath) ?? string.Empty;
                    var ext = System.IO.Path.GetExtension(currentPath);
                    string stem;
                    if (tracks.Count == 1 && result.CustomFileName != null)
                        stem = TrackFileEditorService.SanitizeFileStem(result.CustomFileName);
                    else
                        stem = TrackFileEditorService.BuildFileStem(
                            result.RenamePattern,
                            result.Title ?? live.Title,
                            result.Artist ?? live.Artist,
                            result.TrackNumber ?? live.TrackNumber);
                    var target = TrackFileEditorService.ResolveCollisionFreeTarget(dir, stem, ext, currentPath, reserved);
                    if (!string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase))
                        plannedTargets[original] = target;
                    else if (!string.Equals(target, currentPath, StringComparison.Ordinal))
                        plannedTargets[original] = target; // case-only rename
                }
            }

            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var renamedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var wroteTags = 0;
            var renamedFiles = 0;
            var failedOps = 0;
            var skippedPlaying = 0;
            var coverWrites = 0;
            var albumIdsBefore = SelectedAlbum?.Tracks.Select(t => t.Id).ToHashSet();
            string? firstError = null;
            var appliedCoverTo = new List<string>();
            var removedCoverFrom = new List<string>();

            StatusMessage = tracks.Count > 1
                ? $"Applying changes to {tracks.Count} file(s)…"
                : "Saving changes to file…";

            await Task.Run(() =>
            {
                foreach (var original in tracks)
                {
                    var live = _allTracks.FirstOrDefault(x => x.Id == original.Id);
                    if (live == null) continue;
                    var path = live.FilePath;
                    var folderArt = ArtworkService.FindFolderArtwork(System.IO.Path.GetDirectoryName(path));

                    try
                    {
                        if (writeToFiles)
                        {
                            if (hasTagEdit)
                            {
                                if (playingPath != null && string.Equals(path, playingPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    skippedPlaying++;
                                    // Still reflect the edit in the library right away.
                                    if (result.Title != null || result.Artist != null || result.Album != null)
                                        _db.SaveOverride(path, new DatabaseService.Override(result.Title, result.Artist, result.Album));
                                }
                                else
                                {
                                    var (ok, error) = TrackFileEditorService.WriteTags(path, tagEditTemplate);
                                    if (ok)
                                    {
                                        wroteTags++;
                                        if (coverJpeg != null || result.RemoveCover) coverWrites++;
                                        _db.ClearOverrideFields(path, result.Title != null, result.Artist != null, result.Album != null);
                                    }
                                    else
                                    {
                                        failedOps++;
                                        firstError ??= error;
                                        if (result.Title != null || result.Artist != null || result.Album != null)
                                            _db.SaveOverride(path, new DatabaseService.Override(result.Title, result.Artist, result.Album));
                                    }
                                }
                            }

                            if (result.CoverImagePath != null || result.RemoveCover)
                            {
                                var artPath = result.CoverImagePath != null ? coverCachePath : folderArt;
                                try
                                {
                                    _db.SetArtworkPath(path, artPath);
                                    if (result.CoverImagePath != null) appliedCoverTo.Add(path);
                                    else removedCoverFrom.Add(path);
                                }
                                catch { }
                            }

                            if (plannedTargets.TryGetValue(original, out var targetPath) && !string.IsNullOrEmpty(targetPath))
                            {
                                var (ok, newPath, error) = TrackFileEditorService.RenameOnDisk(path, targetPath);
                                if (ok)
                                {
                                    _db.UpdateTrackPathCasing(live.Id, path, newPath);
                                    if (!string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase))
                                        renamedMap[path] = newPath;
                                    renamedFiles++;
                                }
                                else
                                {
                                    failedOps++;
                                    firstError ??= error;
                                }
                            }
                        }
                        else
                        {
                            // Library-only mode: overrides in SQLite, files untouched.
                            if (result.Title != null || result.Artist != null || result.Album != null)
                                _db.SaveOverride(path, new DatabaseService.Override(result.Title, result.Artist, result.Album));
                            if (result.CoverImagePath != null)
                            {
                                _db.SetArtworkPath(path, coverCachePath);
                                appliedCoverTo.Add(path);
                            }
                            else if (result.RemoveCover)
                            {
                                _db.SetArtworkPath(path, folderArt);
                                removedCoverFrom.Add(path);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        failedOps++;
                        firstError ??= ex.Message;
                    }
                }
            });

            _overrides = _db.GetOverrides();
            await ReloadAfterDirectFileEditsAsync(renamedMap, rescanDisk: writeToFiles && (wroteTags > 0 || renamedFiles > 0));

            // A cover written/removed on a track whose tag write was skipped or partial still refreshes visually.
            // Read the database once for the whole batch instead of once per path.
            var dbArtwork = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _db.GetAllTracks())
                dbArtwork.TryAdd(t.FilePath, t.ArtworkPath);
            foreach (var p in appliedCoverTo)
            {
                var live = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, p, StringComparison.OrdinalIgnoreCase));
                if (live != null)
                {
                    if (dbArtwork.TryGetValue(p, out var art))
                        live.ArtworkPath = art;
                    live.Thumbnail = _artwork.LoadImage(live.ArtworkPath, 96);
                }
            }
            foreach (var p in removedCoverFrom)
            {
                var live = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, p, StringComparison.OrdinalIgnoreCase));
                if (live != null)
                {
                    live.ArtworkPath = ArtworkService.FindFolderArtwork(System.IO.Path.GetDirectoryName(p));
                    live.Thumbnail = _artwork.LoadImage(live.ArtworkPath, 96);
                }
            }

            RebuildGroups();
            // If a batch rename moved every file out of the open album, follow it by track id.
            if (albumIdsBefore is { Count: > 0 } && SelectedAlbum == null)
            {
                SelectedAlbum = Albums.FirstOrDefault(a => a.Tracks.Any(t => albumIdsBefore.Contains(t.Id)));
                if (SelectedAlbum != null) RefreshDisplayedTracks();
            }
            RefreshDisplayedTracks();
            RefreshHome();
            UpdatePlaylistCovers();
            OnPropertyChanged(nameof(PageTitle));
            RefreshCurrentTrackAfterEdit();

            var doneParts = new List<string>();
            if (wroteTags > 0) doneParts.Add($"tags updated on {wroteTags} file(s)");
            if (renamedFiles > 0) doneParts.Add($"renamed {renamedFiles} file(s)");
            if (result.CoverImagePath != null && !writeToFiles) doneParts.Add("cover updated in the library");
            if (writeToFiles && coverWrites > 0)
                doneParts.Add(result.RemoveCover ? $"cover removed from {coverWrites} file(s)" : $"cover embedded in {coverWrites} file(s)");

            string summary;
            if (doneParts.Count > 0)
            {
                var text = string.Join(", ", doneParts);
                summary = char.ToUpperInvariant(text[0]) + text[1..] + ".";
            }
            else
                summary = writeToFiles ? "No files were changed." : "Library updated (files on disk unchanged).";

            if (skippedPlaying > 0)
                summary += $" {skippedPlaying} currently playing file(s) weren't rewritten on disk — skip to another song to edit that file.";
            if (failedOps > 0)
                summary += $" {failedOps} file operation(s) failed" + (string.IsNullOrWhiteSpace(firstError) ? "." : $" ({ShortReason(firstError)}).");
            StatusMessage = summary;
        }

        private static string ShortReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "locked or unsupported";
            var r = reason.Replace('\n', ' ').Trim();
            return r.Length > 90 ? r[..90] + "…" : r;
        }

        /// <summary>Runs one quiet incremental rescan after tag/rename edits so raw tags, sizes and
        /// embedded covers in SQLite match disk, then reconciles queue, playlist and player instances.</summary>
        private async Task ReloadAfterDirectFileEditsAsync(Dictionary<string, string> pathMap, bool rescanDisk)
        {
            _overrides = _db.GetOverrides();
            var musicFolder = MusicFolder;
            if (rescanDisk && !string.IsNullOrWhiteSpace(musicFolder) && System.IO.Directory.Exists(musicFolder) && !IsScanning)
            {
                IsScanning = true;
                try { await _scanner.ScanFolderAsync(musicFolder!); }
                catch { }
                finally
                {
                    IsScanning = false;
                    if (_rescanRequestedDuringScan)
                    {
                        _rescanRequestedDuringScan = false;
                        SafeBeginInvoke(() => _ = RescanLibraryAsync());
                    }
                }
            }

            ReloadFromDatabase(pathMap.Count > 0 ? pathMap : null);
            RefreshPlaylists();
            UpdatePlaylistCovers();
            NotifyCurrentTrackChanged();
        }

        private void RefreshCurrentTrackAfterEdit()
        {
            if (CurrentTrack != null)
            {
                var live = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, CurrentTrack.FilePath, StringComparison.OrdinalIgnoreCase));
                if (live != null)
                {
                    if (!ReferenceEquals(live, CurrentTrack))
                        CurrentTrack = live;
                    else
                    {
                        CurrentTrack.Title = live.Title;
                        CurrentTrack.Artist = live.Artist;
                        CurrentTrack.Album = live.Album;
                    }
                    try { CurrentArtwork = _artwork.LoadImage(CurrentTrack.ArtworkPath, 600) ?? CurrentTrack.Thumbnail; } catch { }
                }
            }
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(CurrentArtist));
            OnPropertyChanged(nameof(CurrentAlbum));
        }

        /// <summary>Quick single-file rename from the context menu; keeps tags, playlists and queue intact.</summary>
        public async void RenameTrackFile(Track track)
        {
            var live = track == null ? null : _allTracks.FirstOrDefault(t => t.Id == track.Id) ?? _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase));
            if (live == null || !System.IO.File.Exists(live.FilePath))
            {
                StatusMessage = "That file is no longer in its folder.";
                return;
            }

            var dir = System.IO.Path.GetDirectoryName(live.FilePath) ?? string.Empty;
            var ext = System.IO.Path.GetExtension(live.FilePath);
            var currentStem = System.IO.Path.GetFileNameWithoutExtension(live.FilePath);
            var owner = Application.Current?.MainWindow;
            var extLabel = string.IsNullOrEmpty(ext) ? string.Empty : $" (the {ext} extension stays automatically)";
            var prompt = new Views.PromptDialog("Rename file", "New file name" + extLabel, currentStem);
            if (owner != null) prompt.Owner = owner;
            if (prompt.ShowDialog() != true || string.IsNullOrWhiteSpace(prompt.ResponseText))
                return;

            try
            {
                var stem = TrackFileEditorService.SanitizeFileStem(prompt.ResponseText);
                if (stem.Equals(currentStem, StringComparison.Ordinal))
                    return;
                var target = System.IO.Path.Combine(dir, stem + ext);
                if (System.IO.File.Exists(target)
                    && !string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(live.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    StatusMessage = $"\"{stem}{ext}\" already exists in that folder — pick another name.";
                    return;
                }

                var (ok, newPath, error) = await Task.Run(() => TrackFileEditorService.RenameOnDisk(live.FilePath, target));
                if (!ok)
                {
                    StatusMessage = $"Couldn't rename the file: {ShortReason(error)}.";
                    return;
                }

                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.Equals(live.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
                    map[live.FilePath] = newPath;
                _db.UpdateTrackPathCasing(live.Id, live.FilePath, newPath);
                await ReloadAfterDirectFileEditsAsync(map, rescanDisk: true);
                StatusMessage = $"Renamed to \"{System.IO.Path.GetFileName(newPath)}\".";
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't rename the file: " + ShortReason(ex.Message);
            }
        }
        private IReadOnlyList<Track>? _deferredOnlineLookup;
        private Views.OnlineFixWindow? _onlineFixWindow;

        /// <summary>True when a track shows no cover at all, so a fetched one is worth keeping.</summary>
        private static bool HasNoArt(Track t) => string.IsNullOrEmpty(t.ArtworkPath) || !System.IO.File.Exists(t.ArtworkPath);

        /// <summary>MusicBrainz lookup started from the edit dialog for one song. The confirmed release fills the boxes; the user still presses Save.</summary>
        private void LookUpOnline(Views.EditDialog dialog, IReadOnlyList<Track> seed)
        {
            if (seed.Count != 1)
            {
                _deferredOnlineLookup = seed.ToList();
                return;
            }

            var track = seed[0];
            using var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress);
            var window = new Views.OnlineLookupWindow(dialog.SongTitle, dialog.Artist, dialog.Album, online, HasNoArt(track),
                track.DurationSeconds, track.TrackNumber, track.Isrc, track.MusicBrainzRecordingId, track.MusicBrainzReleaseId);
            if (dialog.IsLoaded)
                window.Owner = dialog;
            if (window.ShowDialog() != true || window.Confirmed == null) return;

            var release = window.Confirmed;
            // Album comes from the release, and the confirmed track's title replaces a messy download title;
            // the song's own clean singer stays unless it was missing.
            var title = string.IsNullOrWhiteSpace(window.ConfirmedTrackTitle) ? null : window.ConfirmedTrackTitle;
            dialog.ApplyLookup(IsMissing(dialog.Artist) ? release.Artist : dialog.Artist, release.Title, title,
                window.ConfirmedTrackNumber > 0 ? window.ConfirmedTrackNumber : null);
            dialog.ApplyCover(window.CoverPath);
        }

        /// <summary>Shown on the Settings page.</summary>
        public string MissingInfoText
        {
            get
            {
                if (_allTracks.Count == 0) return "No tracks in the library yet.";
                var missing = _allTracks.Count(NeedsInfo);
                return missing == 0
                    ? "Every track has an album name."
                    : $"{missing} of {_allTracks.Count} tracks have no album name.";
            }
        }

        private static bool IsMissing(string? value)
            => string.IsNullOrWhiteSpace(value)
               || value.Trim().Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
               || value.Trim().Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase);

        private static bool NeedsInfo(Track t) => IsMissing(t.Album) || IsMissing(t.Artist);

        private string OnlineCacheDirectory() => System.IO.Path.Combine(_db.ArtworkCacheDirectory, "online");

        /// <summary>
        /// Asks MusicBrainz about every given song in one pass. The user reviews the matches in a list and nothing is
        /// saved until Apply; then only the album and a missing singer are filled in, plus cover art where a track has none.
        /// </summary>
        public void FillAlbumsOnline(IReadOnlyList<Track> tracks)
        {
            if (_onlineFixWindow != null)
            {
                _onlineFixWindow.Activate();
                return;
            }

            // One lookup per distinct song, so two copies of a file share a result.
            var songs = new Dictionary<string, OnlineFixItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tracks)
            {
                var key = t.Title.Trim() + " / " + t.Artist.Trim();
                if (!songs.TryGetValue(key, out var item))
                {
                    songs[key] = item = new OnlineFixItem
                    {
                        Title = t.Title,
                        Artist = t.Artist,
                        HasAlbum = !IsMissing(t.Album),
                        FolderPath = t.FolderPath
                    };
                }
                // Copies of a song share one lookup; fill any gaps from whichever copy carries them.
                if (item.Album.Length == 0 && !IsMissing(t.Album)) item.Album = t.Album;
                if (item.DurationSeconds <= 0 && t.DurationSeconds > 0) item.DurationSeconds = t.DurationSeconds;
                if (item.TrackNumber <= 0 && t.TrackNumber > 0) item.TrackNumber = t.TrackNumber;
                if (item.Isrc.Length == 0) item.Isrc = t.Isrc;
                if (item.RecordingId.Length == 0) item.RecordingId = t.MusicBrainzRecordingId;
                if (item.ReleaseId.Length == 0) item.ReleaseId = t.MusicBrainzReleaseId;
                if (item.FolderPath.Length == 0) item.FolderPath = t.FolderPath;
                item.Tracks.Add(t);
            }
            if (songs.Count == 0)
            {
                StatusMessage = "There is nothing to look up.";
                return;
            }

            var items = songs.Values.ToList();
            var bare = items.Count(i => !i.HasAlbum);
            var intro = bare == items.Count
                ? $"{items.Count} song" + (items.Count == 1 ? " has" : "s have") + " no album name."
                : $"{items.Count} song" + (items.Count == 1 ? "" : "s") + " to look up, " + bare + " of them without an album name.";

            // Modeless on purpose: the lookup takes minutes, and playback and the main window stay usable meanwhile.
            var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress);
            Views.OnlineFixWindow window;
            try
            {
                window = new Views.OnlineFixWindow(intro, items, online);
                if (Application.Current?.MainWindow is Window mainWindow)
                    window.Owner = mainWindow;
            }
            catch
            {
                online.Dispose();
                throw;
            }
            _onlineFixWindow = window;
            window.ApplyRequested += (_, _) => ApplyOnlineFixItems(items, window.WriteToFiles);
            // Closing cancels the pass; dispose the HTTP client only once its tasks have ended.
            window.Closed += async (_, _) =>
            {
                _onlineFixWindow = null;
                await window.WaitForActivePassAsync();
                online.Dispose();
            };
            window.Show();
        }

        private async void ApplyOnlineFixItems(List<OnlineFixItem> items, bool writeToFiles)
        {
            try
            {
                await ApplyOnlineFixItemsCoreAsync(items, writeToFiles);
            }
            catch (Exception ex)
            {
                StatusMessage = "Couldn't finish applying matches: " + ShortReason(ex.Message);
            }
        }

        private async Task ApplyOnlineFixItemsCoreAsync(List<OnlineFixItem> items, bool writeToFiles)
        {
            var kept = items.Where(i => i.Checked && i.Release != null).ToList();
            if (kept.Count == 0) return;

            var changed = 0;
            var wroteTags = 0;
            var failedTags = 0;
            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var writesToRun = new List<(Track Live, string? Artist, string? Album)>();
            var uncovered = new Dictionary<string, (OnlineRelease Release, List<Track> Tracks)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in kept)
            {
                var release = item.Release!;
                foreach (var t in item.Tracks)
                {
                    // The lookup can run for minutes while the user edits tags or a rescan
                    // replaces Track instances; always write from the live library copy.
                    var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase));
                    if (live == null)
                        continue;
                    var artist = IsMissing(live.Artist) && !string.IsNullOrWhiteSpace(release.Artist) ? release.Artist.Trim() : null;
                    var album = string.IsNullOrWhiteSpace(release.Title) ? null : release.Title.Trim();
                    if (writeToFiles)
                        writesToRun.Add((live, artist, album));
                    else
                    {
                        try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); }
                        catch { continue; }
                    }
                    if (HasNoArt(live))
                    {
                        var key = release.Source + ":" + release.Id;
                        if (!uncovered.TryGetValue(key, out var entry))
                            uncovered[key] = entry = (release, new List<Track>());
                        entry.Tracks.Add(live);
                    }
                    changed++;
                }
            }

            if (writeToFiles && writesToRun.Count > 0)
            {
                StatusMessage = $"Writing album info to {writesToRun.Count} audio file(s)…";
                var result = await Task.Run(() =>
                {
                    var ok = 0;
                    var bad = 0;
                    foreach (var (live, artist, album) in writesToRun)
                    {
                        if (playingPath != null && string.Equals(live.FilePath, playingPath, StringComparison.OrdinalIgnoreCase))
                        {
                            // The file is open in the player: keep the library override for now.
                            try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); } catch { }
                            bad++;
                            continue;
                        }
                        var edit = new TrackFileEditorService.TagEdit(null, artist, album, null, null, RemoveCover: false);
                        var (written, _) = TrackFileEditorService.WriteTags(live.FilePath, edit);
                        if (written)
                        {
                            ok++;
                            try { _db.ClearOverrideFields(live.FilePath, title: false, artist: artist != null, album: album != null); } catch { }
                        }
                        else
                        {
                            bad++;
                            try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); } catch { }
                        }
                    }
                    return (ok, bad);
                });
                wroteTags = result.ok;
                failedTags = result.bad;
                _overrides = _db.GetOverrides();
                await ReloadAfterDirectFileEditsAsync(new Dictionary<string, string>(), rescanDisk: wroteTags > 0);
            }

            RecleanLibrary();
            RebuildGroups();
            RefreshDisplayedTracks();
            var baseMessage = $"Album names filled in for {changed} track" + (changed == 1 ? "." : "s.");
            if (writeToFiles)
                baseMessage = $"Album names written to {wroteTags} file(s)" + (failedTags > 0 ? $"; {failedTags} couldn't be written on disk (kept in the library)." : ".");
            StatusMessage = baseMessage;
            if (uncovered.Count > 0) _ = FetchCoversAsync(uncovered, writeToFiles);
        }

        // Covers come after the names, a few at a time, so the library is usable while they arrive.
        private async Task FetchCoversAsync(Dictionary<string, (OnlineRelease Release, List<Track> Tracks)> releases, bool writeToFiles = false)
        {
            var queue = new Queue<KeyValuePair<string, (OnlineRelease Release, List<Track> Tracks)>>(releases);
            var flying = new List<(Task<string?> Fetch, List<Track> Tracks)>();
            var done = 0;
            var added = 0;
            var embedded = 0;
            var anyCoverEmbedded = false;
            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            StatusMessage = $"Fetching cover art for {releases.Count} album" + (releases.Count == 1 ? "" : "s") + "…";
            try
            {
                using var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress);
                while (queue.Count > 0 || flying.Count > 0)
                {
                    while (queue.Count > 0 && flying.Count < 3)
                    {
                        var next = queue.Dequeue();
                        flying.Add((online.DownloadCoverAsync(next.Value.Release, next.Value.Tracks[0].Artist + " - " + next.Value.Tracks[0].Album), next.Value.Tracks));
                    }

                    var finished = await Task.WhenAny(flying.Select(f => f.Fetch));
                    var current = flying.First(f => f.Fetch == finished);
                    flying.Remove(current);

                    string? path = null;
                    try { path = await finished; } catch { }
                    done++;
                    if (path != null)
                    {
                        added++;
                        foreach (var t in current.Tracks)
                            SetCover(t, path);

                        if (writeToFiles)
                        {
                            byte[]? jpeg = await Task.Run(() => TrackFileEditorService.PrepareCoverJpeg(path));
                            if (jpeg != null)
                            {
                                foreach (var t in current.Tracks)
                                {
                                    var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t;
                                    if (playingPath != null && string.Equals(live.FilePath, playingPath, StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    var localPath = live.FilePath;
                                    var ok = await Task.Run(() => TrackFileEditorService.WriteTags(
                                        localPath, new TrackFileEditorService.TagEdit(null, null, null, null, jpeg, RemoveCover: false)));
                                    if (ok.Ok)
                                    {
                                        embedded++;
                                        anyCoverEmbedded = true;
                                    }
                                }
                            }
                        }
                    }
                    if (done % 5 == 0 || done == releases.Count)
                        StatusMessage = $"Cover art {done} of {releases.Count}…";
                }
                if (anyCoverEmbedded)
                    await ReloadAfterDirectFileEditsAsync(new Dictionary<string, string>(), rescanDisk: true);
                if (added > 0)
                {
                    RebuildGroups();
                    UpdatePlaylistCovers();
                }
                StatusMessage = added > 0
                    ? $"Cover art added for {added} album" + (added == 1 ? "." : "s.") + (writeToFiles && embedded > 0 ? $" Embedded into {embedded} file(s)." : string.Empty)
                    : string.Empty;
            }
            catch (Exception)
            {
                // Covers are a bonus; losing the connection on the way leaves the names in place.
                try { StatusMessage = added > 0 ? $"Cover art added for {added} album" + (added == 1 ? "." : "s.") : string.Empty; } catch { }
            }
        }

        private void SetCover(Track t, string path)
        {
            if (t == null) return;
            try { _db.SetArtworkPath(t.FilePath, path); } catch { }
            // A rescan can replace Track instances while covers are downloading: always update
            // the live library copy so tiles and rows show the new art without another reload.
            var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t;
            live.ArtworkPath = path;
            try { live.Thumbnail = _artwork.LoadImage(path, 96); } catch { }
            if (CurrentTrack != null && string.Equals(CurrentTrack.FilePath, live.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                try { CurrentArtwork = _artwork.LoadImage(path, 600) ?? CurrentArtwork; } catch { }
            }
        }
    }
}
