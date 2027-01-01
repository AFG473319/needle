using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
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
                t.Album = NormalizeAlbum(ov?.Album ?? album);

                // Explicitly cleared overrides match how an empty tag reads back from disk;
                // an empty album is valid because singles need no album.
                if (ov?.Title != null && string.IsNullOrWhiteSpace(t.Title))
                    t.Title = System.IO.Path.GetFileNameWithoutExtension(t.FilePath);
                if (ov?.Artist != null && string.IsNullOrWhiteSpace(ov.Artist))
                    t.Artist = "Unknown Artist";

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
            OnPropertyChanged(nameof(SingleAlbumText));
            OnPropertyChanged(nameof(HasSingleAlbumTags));
            NotifyCurrentTrackChanged();
        }

        /// <summary>Tracks loaded from the database elsewhere (playlists, queue) are swapped for the library's copies, which carry the effective tags.</summary>
        private List<Track> WithEffectiveTags(IEnumerable<Track> tracks)
            => tracks.Select(t => _allTracks.FirstOrDefault(l => l.FilePath.Equals(t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t).ToList();

        public RelayCommand RecleanCommand { get; private set; } = null!;
        public RelayCommand FillAlbumsOnlineCommand { get; private set; } = null!;
        public RelayCommand ApplyLibraryToFilesCommand { get; private set; } = null!;
        public RelayCommand ClearSingleAlbumTagsCommand { get; private set; } = null!;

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
            ClearSingleAlbumTagsCommand = new RelayCommand(ClearSingleAlbumTags);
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

            var previewItems = BuildBulkWriteItems(live);
            var dialog = new Views.ApplyToFilesDialog(live.Count, wholeLibrary, live, previewItems);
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

        private static string NormalizeArtistForWrite(string? value)
            => MetadataCleanerService.IsUnknownArtist(value) ? string.Empty : value!.Trim();

        private static string NormalizeAlbumForWrite(string? value)
            => string.IsNullOrWhiteSpace(value) || value.Trim().Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
                ? string.Empty : value.Trim();

        private static string ShortForSummary(string? value, int max = 28)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0) return "(blank)";
            return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
        }

        /// <summary>Compares each song's shown tags and cover with the raw values cached from disk
        /// so the review window can show honest before/after counts before anything is written.</summary>
        private IReadOnlyList<BulkWriteItemInfo> BuildBulkWriteItems(IReadOnlyList<Track> live)
        {
            var playing = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var items = new List<BulkWriteItemInfo>(live.Count);
            foreach (var t in live)
            {
                var path = t.FilePath;
                var exists = File.Exists(path);
                var isPlaying = playing != null && string.Equals(path, playing, StringComparison.OrdinalIgnoreCase);
                var readOnly = false;
                if (exists)
                {
                    try { readOnly = (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
                    catch { }
                }
                var skipped = !exists || isPlaying;
                var skipReason = !exists ? "missing" : (isPlaying ? "playing now" : null);

                _rawTags.TryGetValue(path, out var raw);
                var rawTitle = raw.Title?.Trim() ?? string.Empty;
                var rawArtist = NormalizeArtistForWrite(raw.Artist);
                var rawAlbum = NormalizeAlbumForWrite(raw.Album);
                var libArtist = NormalizeArtistForWrite(t.Artist);
                var libAlbum = NormalizeAlbumForWrite(t.Album);
                _rawTrackNumbers.TryGetValue(path, out var rawTrack);
                _rawArtworkPaths.TryGetValue(path, out var rawArt);

                var titleDiffers = !string.Equals(rawTitle, t.Title.Trim(), StringComparison.Ordinal);
                var artistDiffers = !string.Equals(rawArtist, libArtist, StringComparison.Ordinal);
                var albumDiffers = !string.Equals(rawAlbum, libAlbum, StringComparison.Ordinal);
                var trackDiffers = rawTrack != t.TrackNumber;
                var coverDiffers = !string.IsNullOrEmpty(t.ArtworkPath)
                    && !string.Equals(rawArt, t.ArtworkPath, StringComparison.OrdinalIgnoreCase);

                var changes = new List<string>();
                if (titleDiffers) changes.Add($"title: “{ShortForSummary(rawTitle)}” → “{ShortForSummary(t.Title)}”");
                if (artistDiffers) changes.Add($"artist: {ShortForSummary(rawArtist)} → {ShortForSummary(libArtist)}");
                if (albumDiffers) changes.Add($"album: {ShortForSummary(rawAlbum)} → {ShortForSummary(libAlbum)}");
                if (trackDiffers) changes.Add($"track #: {rawTrack} → {t.TrackNumber}");

                items.Add(new BulkWriteItemInfo(t.Title, t.Artist, t.TrackNumber, path,
                    titleDiffers || artistDiffers || albumDiffers || trackDiffers,
                    coverDiffers, string.Join(" · ", changes), skipped, skipReason, readOnly));
            }
            return items;
        }

        private async Task ApplyLibraryInfoToFilesAsync(IReadOnlyList<Track> tracks, bool writeTags, bool writeCovers, string? renamePattern)
        {
            var byId = new Dictionary<long, Track>();
            var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
            {
                byId[t.Id] = t;
                byPath[t.FilePath] = t;
            }
            var liveList = tracks
                .Select(t => byId.TryGetValue(t.Id, out var a) ? a : (byPath.TryGetValue(t.FilePath, out var b) ? b : null))
                .Where(t => t != null).Cast<Track>()
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

            // Prepare each distinct cover once (many tracks share an album cover).
            var coverCache = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            var distinctCovers = writeCovers
                ? liveList.Select(t => t.ArtworkPath).Where(p => !string.IsNullOrEmpty(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string?>();

            var prepareCount = distinctCovers.Count;
            var progress = prepareCount >= 6
                ? new ApplyProgress("Writing to files",
                    $"Preparing cover art and copying Needle's tags into {liveList.Count} original file{(liveList.Count == 1 ? "" : "s")}.",
                    prepareCount + liveList.Count)
                : null;
            try
            {
                if (prepareCount > 0)
                {
                    var prepTotal = prepareCount + liveList.Count;
                    await Task.Run(() =>
                    {
                        for (var i = 0; i < distinctCovers.Count; i++)
                        {
                            if (progress?.IsCancellationRequested == true) break;
                            var src = distinctCovers[i]!;
                            coverCache[src] = TrackFileEditorService.PrepareCoverJpeg(src);
                            progress?.Report(i + 1, prepTotal, System.IO.Path.GetFileName(src), phase: "Preparing cover art");
                        }
                    });
                    if (progress?.IsCancellationRequested == true)
                    {
                        StatusMessage = "Stopped before writing any files.";
                        progress.Finish(StatusMessage, stopped: true);
                        return;
                    }
                }

                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var plans = new List<(Track Live, TrackFileEditorService.TagEdit Edit, string? Target)>();
                foreach (var t in liveList)
                {
                    byte[]? coverBytes = null;
                    var coverDiffersFromRaw = !string.IsNullOrEmpty(t.ArtworkPath)
                        && (!_rawArtworkPaths.TryGetValue(t.FilePath, out var rawArt)
                            || !string.Equals(rawArt, t.ArtworkPath, StringComparison.OrdinalIgnoreCase));
                    if (writeCovers && coverDiffersFromRaw && !string.IsNullOrEmpty(t.ArtworkPath))
                        coverCache.TryGetValue(t.ArtworkPath, out coverBytes);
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
                }

                if (plans.Count == 0)
                {
                    StatusMessage = "Nothing to write — choose tags, cover art, or a file name pattern.";
                    progress?.Finish(StatusMessage);
                    return;
                }

                var totalSteps = prepareCount + plans.Count;
                if (progress == null && totalSteps >= 6)
                    progress = new ApplyProgress("Writing to files",
                        $"Copying Needle's tags and covers into {plans.Count} original file{(plans.Count == 1 ? "" : "s")} on disk.",
                        totalSteps);
                var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
                    var renamedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var changedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var writtenFiles = 0;
                    var unchangedFiles = 0;
                    var skippedPlaying = 0;
                    var stoppedEarly = false;
                    string? firstError = null;
                    StatusMessage = $"Writing library info to {plans.Count} file(s)…";
                    progress?.Report(prepareCount, totalSteps, null, phase: "Writing files");

                    await Task.Run(() =>
                    {
                        for (var i = 0; i < plans.Count; i++)
                        {
                            if (progress?.IsCancellationRequested == true)
                            {
                                stoppedEarly = true;
                                break;
                            }
                            var (live, edit, target) = plans[i];
                            var path = live.FilePath;
                            var isPlaying = playingPath != null && string.Equals(path, playingPath, StringComparison.OrdinalIgnoreCase);
                            if (isPlaying)
                            {
                                // One file is reported once: playing files stay untouched on disk and are not renamed.
                                skippedPlaying++;
                                progress?.Report(prepareCount + i + 1, totalSteps, live.Title,
                                    BuildProgressDetails(writtenFiles, unchangedFiles, skippedPlaying, failedPaths.Count), "Writing files");
                                continue;
                            }

                            var changedThisFile = false;
                            var tagFailed = false;
                            try
                            {
                                if (TrackFileEditorService.HasAnyTagChange(edit))
                                {
                                    var (ok, changed, error) = TrackFileEditorService.WriteTags(path, edit);
                                    if (ok)
                                    {
                                        if (changed)
                                        {
                                            changedThisFile = true;
                                            changedPaths.Add(path);
                                        }
                                        _db.ClearOverrideFields(path, edit.Title != null, edit.Artist != null, edit.Album != null,
                                            trackNumber: edit.TrackNumber != null, cover: edit.CoverJpegBytes != null || edit.RemoveCover);
                                    }
                                    else
                                    {
                                        tagFailed = true;
                                        if (failedPaths.Add(path)) firstError ??= error;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                tagFailed = true;
                                if (failedPaths.Add(path)) firstError ??= ex.Message;
                            }

                            if (target != null && !tagFailed)
                            {
                                try
                                {
                                    var (ok, newPath, error) = TrackFileEditorService.RenameOnDisk(path, target);
                                    if (ok)
                                    {
                                        _db.UpdateTrackPathCasing(live.Id, path, newPath);
                                        if (!string.Equals(path, newPath, StringComparison.Ordinal))
                                        {
                                            renamedMap[path] = newPath;
                                            changedPaths.Remove(path);
                                            changedPaths.Add(newPath);
                                            changedThisFile = true;
                                        }
                                    }
                                    else if (failedPaths.Add(path))
                                    {
                                        firstError ??= error;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    if (failedPaths.Add(path)) firstError ??= ex.Message;
                                }
                            }

                            if (!tagFailed && !failedPaths.Contains(path))
                            {
                                if (changedThisFile) writtenFiles++;
                                else unchangedFiles++;
                            }
                            progress?.Report(prepareCount + i + 1, totalSteps, live.Title,
                                BuildProgressDetails(writtenFiles, unchangedFiles, skippedPlaying, failedPaths.Count), "Writing files");
                        }
                    });

                    progress?.Report(totalSteps, totalSteps, null,
                        BuildProgressDetails(writtenFiles, unchangedFiles, skippedPlaying, failedPaths.Count), "Refreshing library");
                    await YieldForProgressAsync();

                    await RefreshRawTracksOnDiskAsync(changedPaths, renamedMap);
                    _overrides = _db.GetOverrides();
                    ReloadFromDatabase(renamedMap.Count > 0 ? renamedMap : null);
                    RefreshPlaylists();
                    UpdatePlaylistCovers();
                    RefreshCurrentTrackAfterEdit();

                    var totalPlanned = plans.Count;
                    var summary = writtenFiles == 0 && unchangedFiles > 0 && skippedPlaying == 0 && failedPaths.Count == 0
                        ? $"Already up to date — all {unchangedFiles} file(s) match Needle."
                        : $"Updated {writtenFiles} of {totalPlanned} file(s) on disk.";
                    if (unchangedFiles > 0) summary += $" {unchangedFiles} already matched.";
                    if (skippedPlaying > 0) summary += $" {skippedPlaying} playing file(s) left unchanged.";
                    if (failedPaths.Count > 0) summary += $" {failedPaths.Count} failed" + (string.IsNullOrWhiteSpace(firstError) ? "." : $" ({ShortReason(firstError)}).");
                    if (stoppedEarly) summary += " Stopped — the remaining files were left unchanged.";
                    StatusMessage = summary;
                    progress?.Finish(summary, stopped: stoppedEarly);
            }
            finally
            {
                progress?.Dispose();
            }
        }

        private static string BuildProgressDetails(int updated, int unchanged, int skipped, int failed)
        {
            var parts = new List<string>();
            if (updated > 0) parts.Add($"{updated} updated");
            if (unchanged > 0) parts.Add($"{unchanged} unchanged");
            if (skipped > 0) parts.Add($"{skipped} skipped");
            if (failed > 0) parts.Add($"{failed} failed");
            return string.Join(" · ", parts);
        }

        public async void EditTracks(IReadOnlyList<Track> tracks)
        {
            if (tracks == null || tracks.Count == 0) return;
            var byId = new Dictionary<long, Track>();
            var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
            {
                byId[t.Id] = t;
                byPath[t.FilePath] = t;
            }
            var liveTracks = tracks
                .Select(original => byId.TryGetValue(original.Id, out var a) ? a : (byPath.TryGetValue(original.FilePath, out var b) ? b : null))
                .Where(t => t != null)
                .Cast<Track>()
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (liveTracks.Count == 0)
                return;

            // Follow the visible list order so "number tracks in list order" matches what the user sees.
            if (liveTracks.Count > 1 && DisplayedTracks.Count > 0)
            {
                var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < DisplayedTracks.Count; i++)
                    order.TryAdd(DisplayedTracks[i].FilePath, i);
                liveTracks = liveTracks.Select((t, idx) => (t, idx))
                    .OrderBy(x => order.TryGetValue(x.t.FilePath, out var pos) ? pos : 1000000 + x.idx)
                    .Select(x => x.t)
                    .ToList();
            }

            _overrides = _db.GetOverrides();
            var first = liveTracks[0];
            var one = liveTracks.Count == 1;
            var commonArtist = one || liveTracks.All(t => string.Equals(t.Artist, first.Artist, StringComparison.OrdinalIgnoreCase))
                ? first.Artist : string.Empty;
            var commonAlbum = one || liveTracks.All(t => string.Equals(t.Album, first.Album, StringComparison.OrdinalIgnoreCase))
                ? first.Album : string.Empty;
            var commonArtwork = one || liveTracks.All(t => string.Equals(t.ArtworkPath, first.ArtworkPath, StringComparison.OrdinalIgnoreCase))
                ? first.ArtworkPath : null;

            var hasOverrides = liveTracks.Any(t => HasEffectiveOverrides(t.FilePath));
            string? contextNote = null;
            if (one && _rawTags.TryGetValue(first.FilePath, out var raw))
            {
                bool differsFromDisk = !string.Equals(raw.Title?.Trim(), first.Title.Trim(), StringComparison.Ordinal)
                    || !string.Equals(raw.Artist?.Trim(), first.Artist.Trim(), StringComparison.Ordinal)
                    || !string.Equals(raw.Album?.Trim(), first.Album.Trim(), StringComparison.Ordinal);
                if (differsFromDisk)
                    contextNote = "Needle shows cleaned or edited tags for this song. Saving to files updates the tags inside the audio file itself.";
            }
            else if (!one && hasOverrides)
            {
                contextNote = "Some selected songs have edits saved only in Needle. Any field you change here applies to all selected songs.";
            }

            _deferredOnlineLookup = null;
            var dialog = new Views.EditDialog(
                one ? "Edit song" : $"Edit {liveTracks.Count} songs",
                one ? first.Title : null, commonArtist, commonAlbum,
                first.TrackNumber, commonArtwork, liveTracks,
                hasOverrides: hasOverrides, contextNote: contextNote);
            if (Application.Current?.MainWindow is Window mainWindow)
                dialog.Owner = mainWindow;
            dialog.OnlineRequested += () => LookUpOnline(dialog, liveTracks);
            var accepted = dialog.ShowDialog() == true;
            var deferred = _deferredOnlineLookup;
            _deferredOnlineLookup = null;

            // Online lookup in batch opens as soon as the modal edit window closes so it is never
            // hidden behind it, and it starts immediately on the button click.
            if (deferred != null)
            {
                if (accepted && dialog.Choice != null)
                    await ApplyEditResultAsync(liveTracks, dialog.Choice);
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

        private bool HasEffectiveOverrides(string path)
        {
            if (!_overrides.TryGetValue(path, out var ov) || ov == null)
                return false;
            return ov.Title != null || ov.Artist != null || ov.Album != null || ov.TrackNumber != null || ov.CoverPath != null;
        }

        private async Task ApplyEditResultAsync(IReadOnlyList<Track> tracks, Views.EditDialog.Outcome result)
        {
            var byId = new Dictionary<long, Track>();
            var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
            {
                byId[t.Id] = t;
                byPath[t.FilePath] = t;
            }
            var targets = tracks
                .Select(t => byId.TryGetValue(t.Id, out var a) ? a : (byPath.TryGetValue(t.FilePath, out var b) ? b : null))
                .Where(t => t != null).Cast<Track>()
                .GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (targets.Count == 0) return;

            if (result.Reset)
            {
                foreach (var live in targets)
                {
                    try { _db.SaveOverride(live.FilePath, null); }
                    catch (Exception ex) { ReportPersistenceError("library edits", ex); }
                }
                _overrides = _db.GetOverrides();
                RecleanLibrary();
                RefreshCurrentTrackAfterEdit();
                OnPropertyChanged(nameof(PageTitle));
                StatusMessage = "Restored tags and covers from the files (files on disk unchanged).";
                return;
            }

            var writeToFiles = result.WriteToFiles;
            var singleMode = result.Title != null;
            byte[]? coverJpeg = null;
            string? coverCachePath = null;
            if (result.CoverImagePath != null)
            {
                coverJpeg = await Task.Run(() => TrackFileEditorService.PrepareCoverJpeg(result.CoverImagePath));
                coverCachePath = coverJpeg != null
                    ? TrackFileEditorService.CacheCoverJpeg(coverJpeg, _db.ArtworkCacheDirectory) ?? result.CoverImagePath
                    : result.CoverImagePath;
            }

            // Plan renames up front with a shared reservation set so no two tracks target
            // the same path and no rename ever overwrites an existing file.
            var plannedTargets = new Dictionary<Track, string>();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? TitleForTrack(Track live, int index)
            {
                if (result.Title != null) return result.Title;
                if (!string.IsNullOrEmpty(result.TitleFind))
                    return Views.EditDialog.ApplyTitleFindReplace(live.Title, result.TitleFind, result.TitleReplace);
                return null;
            }
            int? TrackNumberForTrack(Track live, int index)
                => result.RenumberStart.HasValue ? Math.Clamp(result.RenumberStart.Value + index, 0, 9999) : result.TrackNumber;

            if (writeToFiles && !string.IsNullOrEmpty(result.RenamePattern))
            {
                for (var ti = 0; ti < targets.Count; ti++)
                {
                    var live = targets[ti];
                    var currentPath = live.FilePath;
                    var dir = System.IO.Path.GetDirectoryName(currentPath) ?? string.Empty;
                    var ext = System.IO.Path.GetExtension(currentPath);
                    string stem;
                    if (targets.Count == 1 && result.CustomFileName != null)
                        stem = TrackFileEditorService.SanitizeFileStem(result.CustomFileName);
                    else
                        stem = TrackFileEditorService.BuildFileStem(
                            result.RenamePattern,
                            TitleForTrack(live, ti) ?? live.Title,
                            result.Artist ?? live.Artist,
                            TrackNumberForTrack(live, ti) ?? live.TrackNumber);
                    var target = TrackFileEditorService.ResolveCollisionFreeTarget(dir, stem, ext, currentPath, reserved);
                    if (!string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(target, currentPath, StringComparison.Ordinal))
                        plannedTargets[live] = target;
                }
            }

            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var renamedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var changedDiskPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var touchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failedTagsOnlyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tagChangedCount = 0;
            var libraryEditsSaved = 0;
            var skippedPlaying = 0;
            string? firstError = null;
            var albumIdsBefore = SelectedAlbum?.Tracks.Select(t => t.Id).ToHashSet();

            StatusMessage = targets.Count > 1
                ? $"Saving changes for {targets.Count} songs…"
                : (writeToFiles ? "Saving changes to file…" : "Saving changes in Needle…");

            var progress = targets.Count >= 6
                ? new ApplyProgress("Saving changes", $"Saving changes for {targets.Count} song{(targets.Count == 1 ? "" : "s")}…", targets.Count)
                : null;
            var stoppedEarly = false;
            try
            {
                await Task.Run(() =>
                {
                    for (var ti = 0; ti < targets.Count; ti++)
                    {
                        if (progress?.IsCancellationRequested == true)
                        {
                            stoppedEarly = true;
                            break;
                        }
                        var live = targets[ti];
                        var path = live.FilePath;
                        // Cover bytes are written when the user chose/removed a cover here, or when the
                        // library's cover differs from the file's own cover (flushes library-only covers).
                        byte[]? coverForWrite = null;
                        if (writeToFiles && !result.RemoveCover && coverJpeg != null)
                        {
                            var coverDiffersFromDisk = _rawArtworkPaths.TryGetValue(path, out var rawArt)
                                ? !string.Equals(rawArt, result.CoverImagePath, StringComparison.OrdinalIgnoreCase)
                                : true;
                            if (result.CoverChanged || coverDiffersFromDisk)
                                coverForWrite = coverJpeg;
                        }

                        var tagEdit = new TrackFileEditorService.TagEdit(
                            TitleForTrack(live, ti), result.Artist, result.Album, TrackNumberForTrack(live, ti),
                            coverForWrite, result.RemoveCover);
                        var hasTagEdit = TrackFileEditorService.HasAnyTagChange(tagEdit);
                        var coverOverrideForEdit = result.RemoveCover
                            ? string.Empty
                            : (result.CoverChanged ? coverCachePath : null);
                        var coverFallback = result.RemoveCover ? string.Empty : (coverForWrite != null ? coverCachePath : null);

                        try
                        {
                            if (!writeToFiles)
                            {
                                // Library-only: store every changed field (including track number and cover) as overrides.
                                var titleOv = tagEdit.Title != null && !string.Equals(tagEdit.Title, live.Title, StringComparison.Ordinal) ? tagEdit.Title : null;
                                var artistOv = result.Artist != null && !string.Equals(result.Artist, live.Artist, StringComparison.Ordinal) ? result.Artist : null;
                                var albumOv = result.Album != null && !string.Equals(result.Album, live.Album, StringComparison.Ordinal) ? result.Album : null;
                                var trackOv = result.TrackNumber.HasValue && result.TrackNumber.Value != live.TrackNumber ? result.TrackNumber : (int?)null;
                                if (titleOv != null || artistOv != null || albumOv != null || trackOv != null || coverOverrideForEdit != null)
                                {
                                    _db.SaveOverride(path, new DatabaseService.Override(titleOv, artistOv, albumOv, trackOv, coverOverrideForEdit));
                                    libraryEditsSaved++;
                                }
                                continue;
                            }

                            var isPlaying = playingPath != null && string.Equals(path, playingPath, StringComparison.OrdinalIgnoreCase);
                            var skipRename = false;

                            if (hasTagEdit)
                            {
                                if (isPlaying)
                                {
                                    skippedPlaying++;
                                    skipRename = true;
                                    SaveFallbackOverrides(path, tagEdit, coverFallback);
                                }
                                else
                                {
                                    var (ok, changed, error) = TrackFileEditorService.WriteTags(path, tagEdit);
                                    if (ok)
                                    {
                                        if (changed) { tagChangedCount++; touchedPaths.Add(path); }
                                        _db.ClearOverrideFields(path, tagEdit.Title != null, tagEdit.Artist != null, tagEdit.Album != null,
                                            trackNumber: tagEdit.TrackNumber != null, cover: tagEdit.CoverJpegBytes != null || tagEdit.RemoveCover);
                                    }
                                    else
                                    {
                                        failedTagsOnlyPaths.Add(path);
                                        failedPaths.Add(path);
                                        firstError ??= error;
                                        skipRename = true; // never rename a file whose tag write just failed
                                        SaveFallbackOverrides(path, tagEdit, coverFallback);
                                    }
                                }
                            }
                            else if (isPlaying && plannedTargets.ContainsKey(live))
                            {
                                skippedPlaying++;
                                skipRename = true;
                            }

                            if (!skipRename && plannedTargets.TryGetValue(live, out var targetPath))
                            {
                                var (ok, newPath, error) = TrackFileEditorService.RenameOnDisk(path, targetPath);
                                if (ok)
                                {
                                    _db.UpdateTrackPathCasing(live.Id, path, newPath);
                                    if (!string.Equals(path, newPath, StringComparison.Ordinal))
                                        renamedMap[path] = newPath;
                                    if (!string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase)
                                        || !string.Equals(path, newPath, StringComparison.Ordinal))
                                        touchedPaths.Add(newPath);
                                }
                                else
                                {
                                    failedPaths.Add(path);
                                    firstError ??= error;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            failedPaths.Add(path);
                            firstError ??= ex.Message;
                        }
                        progress?.Report(ti + 1, targets.Count, live.Title,
                            BuildProgressDetails(tagChangedCount + libraryEditsSaved, 0, skippedPlaying, failedPaths.Count),
                            writeToFiles ? "Writing files" : "Updating library");
                    }
                });

                // Build distinct files modified on disk (a tag write followed by a rename counts once).
                foreach (var oldPath in renamedMap.Keys)
                {
                    if (touchedPaths.Remove(oldPath))
                        touchedPaths.Add(renamedMap[oldPath]);
                }
                changedDiskPaths.UnionWith(touchedPaths);
                foreach (var newPath in renamedMap.Values) changedDiskPaths.Add(newPath);

                progress?.Report(targets.Count, targets.Count, null, null, "Refreshing library");
                await YieldForProgressAsync();

                if (changedDiskPaths.Count > 0)
                    await RefreshRawTracksOnDiskAsync(changedDiskPaths, renamedMap);
                _overrides = _db.GetOverrides();
                ReloadFromDatabase(renamedMap.Count > 0 ? renamedMap : null);
                if (albumIdsBefore is { Count: > 0 } && SelectedAlbum == null)
                {
                    SelectedAlbum = Albums.FirstOrDefault(a => a.Tracks.Any(t => albumIdsBefore.Contains(t.Id)));
                }
                RefreshPlaylists();
                RefreshDisplayedTracks();
                RefreshHome();
                UpdatePlaylistCovers();
                OnPropertyChanged(nameof(PageTitle));
                RefreshCurrentTrackAfterEdit();

                StatusMessage = BuildEditSummary(targets.Count, writeToFiles, changedDiskPaths.Count, tagChangedCount, renamedMap.Count,
                    libraryEditsSaved, skippedPlaying, failedPaths.Count, failedTagCount: failedTagsOnlyPaths.Count, firstError);
                if (stoppedEarly) StatusMessage += " Stopped — the remaining songs were left unchanged.";
                progress?.Finish(StatusMessage, stopped: stoppedEarly);
            }
            finally
            {
                progress?.Dispose();
            }
        }

        private void SaveFallbackOverrides(string path, TrackFileEditorService.TagEdit tagEdit, string? coverOverride)
        {
            _db.SaveOverride(path, new DatabaseService.Override(
                tagEdit.Title, tagEdit.Artist, tagEdit.Album, tagEdit.TrackNumber, coverOverride));
        }

        private static string BuildEditSummary(int total, bool writeToFiles, int changedOnDisk, int tagChangedCount, int renamedCount,
            int libraryEditsSaved, int skippedPlaying, int failedCount, int failedTagCount, string? firstError)
        {
            if (!writeToFiles)
            {
                if (libraryEditsSaved == 0)
                    return "No changes to save (files on disk unchanged).";
                return $"Saved in Needle for {libraryEditsSaved} song(s) — files on disk unchanged.";
            }

            if (total == 1)
            {
                if (failedCount > 0)
                {
                    var reason = string.IsNullOrWhiteSpace(firstError) ? "locked or unsupported" : ShortReason(firstError);
                    return failedTagCount > 0
                        ? $"Couldn't write to file ({reason}). Kept your changes in Needle only."
                        : $"Couldn't rename file ({reason}). Tags were saved.";
                }
                if (skippedPlaying > 0)
                    return "File is playing right now — changes are kept in Needle, not written to disk yet.";
                if (tagChangedCount == 0 && renamedCount == 0)
                    return "File already matches — nothing to write.";
                if (tagChangedCount > 0 && renamedCount > 0)
                    return "Saved tags and renamed the file.";
                return renamedCount > 0 ? "File renamed." : "Saved to file.";
            }

            var summary = $"Updated {changedOnDisk} of {total} files on disk.";
            if (skippedPlaying > 0) summary += $" {skippedPlaying} playing file(s) left unchanged on disk (kept in Needle).";
            if (failedCount > 0)
                summary += $" {failedCount} failed" + (string.IsNullOrWhiteSpace(firstError) ? " (kept in Needle)." : $" ({ShortReason(firstError)} — kept in Needle).");
            return summary;
        }

        private async Task RefreshRawTracksOnDiskAsync(IEnumerable<string> paths, Dictionary<string, string> renamedMap)
        {
            var pathSet = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in renamedMap) pathSet.Add(kv.Value);
            var list = pathSet.Where(System.IO.File.Exists).ToList();
            if (list.Count == 0) return;
            var fresh = await Task.Run(() =>
                list.Select(p => _scanner.ReadTrackFromDisk(p)).Where(t => t != null).Cast<Track>().ToList());
            if (fresh.Count > 0)
                _db.UpsertTracks(fresh);
        }

        private static string ShortReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "locked or unsupported";
            var r = reason.Replace('\n', ' ').Trim();
            return r.Length > 90 ? r[..90] + "…" : r;
        }

        /// <summary>Runs one quiet incremental rescan after tag/rename edits so raw tags, sizes and
        /// embedded covers in SQLite match disk, then reconciles queue, playlist and player instances.</summary>
        private async Task ReloadAfterDirectFileEditsAsync(Dictionary<string, string> pathMap, IEnumerable<string>? writtenPaths = null)
        {
            _overrides = _db.GetOverrides();
            if (writtenPaths != null)
                await RefreshRawTracksOnDiskAsync(writtenPaths, pathMap);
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
            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            var hasLyrics = System.IO.File.Exists(System.IO.Path.ChangeExtension(live.FilePath, ".lrc"));

            (string? Error, string? Hint) ValidateRename(string raw)
            {
                var stem = TrackFileEditorService.SanitizeFileStem(raw);
                if (raw.Length == 0)
                    return ("Enter a file name.", null);
                if (stem.Length == 0)
                    return ("That name has no usable characters.", null);
                if (playingPath != null && string.Equals(live.FilePath, playingPath, StringComparison.OrdinalIgnoreCase))
                    return ("This song is playing right now. Skip to another song before renaming its file.", null);
                if (stem.Equals(currentStem, StringComparison.Ordinal))
                    return ("Enter a different name to rename this file.", null);

                var target = System.IO.Path.Combine(dir, stem + ext);
                if (System.IO.File.Exists(target)
                    && !string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(live.FilePath), StringComparison.OrdinalIgnoreCase))
                    return ($"“{stem}{ext}” already exists in this folder — pick another name.", null);

                var hint = $"Will be saved as “{stem}{ext}”";
                if (hasLyrics) hint += " · adjacent .lrc lyrics move with it";
                if (!string.Equals(raw, stem, StringComparison.Ordinal))
                    hint = $"Invalid characters are removed: “{stem}{ext}”";
                return (null, hint);
            }

            var prompt = new Views.PromptDialog(
                "Rename file",
                "New file name",
                currentStem,
                heading: "Rename file",
                confirmText: "Rename",
                extensionSuffix: string.IsNullOrEmpty(ext) ? null : ext,
                liveCheck: ValidateRename);
            if (Application.Current?.MainWindow is Window owner) prompt.Owner = owner;
            if (prompt.ShowDialog() != true || string.IsNullOrWhiteSpace(prompt.ResponseText))
                return;

            try
            {
                var stem = TrackFileEditorService.SanitizeFileStem(prompt.ResponseText);
                var target = System.IO.Path.Combine(dir, stem + ext);
                if (System.IO.File.Exists(target)
                    && !string.Equals(System.IO.Path.GetFullPath(target), System.IO.Path.GetFullPath(live.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    StatusMessage = $"“{stem}{ext}” already exists — pick another name.";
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
                await ReloadAfterDirectFileEditsAsync(map, new[] { newPath });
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
                dialog.CloseForOnlineLookup();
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
            // Only a missing artist and an existing album tag are filled from the release;
            // singles never gain an invented album. The confirmed track title replaces a messy
            // download title, and the song's own clean singer stays unless it was missing.
            var artist = IsMissing(dialog.Artist) ? release.Artist : dialog.Artist;
            var album = HasAlbumTag(track)
                && (string.IsNullOrWhiteSpace(dialog.Album) || dialog.Album.Trim() == track.Album.Trim())
                && !string.IsNullOrWhiteSpace(release.Title)
                    ? release.Title.Trim()
                    : dialog.Album;
            var title = string.IsNullOrWhiteSpace(window.ConfirmedTrackTitle) ? null : window.ConfirmedTrackTitle;
            dialog.ApplyLookup(artist, album, title,
                window.ConfirmedTrackNumber > 0 ? window.ConfirmedTrackNumber : null);
            dialog.ApplyCover(window.CoverPath);
        }

        /// <summary>Shown under the lyrics row on the Settings page.</summary>
        public string MissingLyricsText
        {
            get
            {
                if (_allTracks.Count == 0)
                    return "No tracks in the library yet.";
                var missing = _allTracks.Count(t => !HasLocalLyricsFile(t));
                return missing == 0
                    ? "Every track already has lyrics on this computer."
                    : $"{missing} of {_allTracks.Count} tracks have no lyrics yet.";
            }
        }

        private bool HasLocalLyricsFile(Track t)
        {
            try
            {
                if (File.Exists(Path.ChangeExtension(t.FilePath, ".lrc")))
                    return true;
                var cached = LyricsService.CachePathFor(t, LyricsCacheDirectory);
                return cached != null && File.Exists(cached);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Shown on the Settings page.</summary>
        public string MissingInfoText
        {
            get
            {
                if (_allTracks.Count == 0) return "No tracks in the library yet.";
                var missing = _allTracks.Count(NeedsInfo);
                return missing == 0
                    ? "Every track has an artist name."
                    : $"{missing} of {_allTracks.Count} tracks have no artist name.";
            }
        }

        /// <summary>Albums are optional; older libraries may still hold the old placeholder tag.</summary>
        private static string NormalizeAlbum(string? value)
        {
            var trimmed = value?.Trim() ?? string.Empty;
            return trimmed.Length == 0 || trimmed.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : trimmed;
        }

        private static bool HasAlbumTag(Track t) => !IsMissing(t.Album);

        private static bool IsMissing(string? value)
            => string.IsNullOrWhiteSpace(value)
               || value.Trim().Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
               || value.Trim().Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase);

        private static bool NeedsInfo(Track t) => IsMissing(t.Artist);

        /// <summary>
        /// Old lookups often tagged each single with its own title as the album name.
        /// A track whose album is shared with sibling tracks is a real album (including
        /// self-titled releases) and is never treated as a leftover single tag.
        /// </summary>
        private static string SingleAlbumKey(Track t)
        {
            var album = NormalizeAlbum(t.Album);
            if (album.Length == 0)
                return string.Empty;
            var artist = ArtistNames.Lead(string.IsNullOrWhiteSpace(t.Artist) ? "Unknown Artist" : t.Artist);
            return album + "\0" + artist;
        }

        private static bool HasSingleSongAlbumTag(Track t, IReadOnlySet<string> sharedAlbumKeys)
        {
            var album = NormalizeAlbum(t.Album);
            return album.Length > 0
                   && album.Equals(t.Title.Trim(), StringComparison.OrdinalIgnoreCase)
                   && !sharedAlbumKeys.Contains(SingleAlbumKey(t));
        }

        private List<Track> SingleAlbumTagCandidates()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
            {
                var key = SingleAlbumKey(t);
                if (key.Length > 0)
                    counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
            }

            var shared = counts.Where(kv => kv.Value >= 2)
                               .Select(kv => kv.Key)
                               .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _allTracks.Where(t => HasSingleSongAlbumTag(t, shared)).ToList();
        }

        public bool HasSingleAlbumTags => SingleAlbumTagCandidates().Count > 0;
        public string SingleAlbumText
        {
            get
            {
                var count = SingleAlbumTagCandidates().Count;
                return count == 0
                    ? "No one-song album tags left to clear."
                    : $"{count} song{(count == 1 ? " has" : "s have")} an album tag matching the song title with no sibling tracks. Clearing updates the library only; audio files are never changed.";
            }
        }

        /// <summary>
        /// Clears leftover "album = song title" tags through SQLite overrides only. The audio files keep
        /// their own tags, so Reset in Edit info can bring an individual one back.
        /// </summary>
        private void ClearSingleAlbumTags()
        {
            var targets = SingleAlbumTagCandidates();
            if (targets.Count == 0)
                return;

            var sample = string.Join("\n", targets.Take(8).Select(t => "• " + t.Title.Trim()));
            var more = targets.Count > 8 ? $"\n\n…and {targets.Count - 8} more." : string.Empty;
            var confirm = new Needle.Views.ConfirmDialog(
                "Clear one-song album tags?",
                $"{targets.Count} song{(targets.Count == 1 ? " has" : "s have")} an album tag matching the title with no sibling tracks:\n\n{sample}{more}\n\nThis updates the library only; audio files are never changed. Individual tags can be restored with Reset in Edit info.",
                "Clear tags",
                danger: true) { Owner = Application.Current?.MainWindow };
            if (confirm.ShowDialog() != true)
                return;

            var cleared = 0;
            foreach (var t in targets)
            {
                try
                {
                    // Null title/artist leaves any existing overrides for those fields intact.
                    _db.SaveOverride(t.FilePath, new DatabaseService.Override(null, null, string.Empty));
                    cleared++;
                }
                catch { }
            }

            RecleanLibrary();
            StatusMessage = cleared == 0
                ? "Those tags could not be updated."
                : $"Cleared one-song album tags for {cleared} song" + (cleared == 1 ? "." : "s.");
        }

        private string OnlineCacheDirectory() => System.IO.Path.Combine(_db.ArtworkCacheDirectory, "online");

        /// <summary>
        /// Asks MusicBrainz about every given song in one pass. The user reviews the matches in a list and nothing is
        /// saved until Apply; then a missing artist is filled in, an existing album tag may be corrected, and cover art
        /// is fetched where a song has none. Songs without an album never gain one.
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
                        HasAlbum = HasAlbumTag(t),
                        FolderPath = t.FolderPath
                    };
                }
                // Copies of a song share one lookup; fill any gaps from whichever copy carries them.
                if (item.Album.Length == 0 && HasAlbumTag(t)) item.Album = t.Album;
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
            var bare = items.Count(i => IsMissing(i.Artist));
            var intro = bare == items.Count
                ? $"{items.Count} song" + (items.Count == 1 ? " has" : "s have") + " no artist name."
                : $"{items.Count} song" + (items.Count == 1 ? "" : "s") + " to look up, " + bare + " of them without an artist name.";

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

            var wroteTags = 0;
            var failedTags = 0;
            var skippedPlaying = 0;
            var savedLibrary = 0;
            var stopped = false;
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
                    // Only correct an album tag that already exists; never invent one for a single.
                    var album = HasAlbumTag(live) && !string.IsNullOrWhiteSpace(release.Title) ? release.Title.Trim() : null;
                    writesToRun.Add((live, artist, album));
                    if (HasNoArt(live))
                    {
                        var key = release.Source + ":" + release.Id;
                        if (!uncovered.TryGetValue(key, out var entry))
                            uncovered[key] = entry = (release, new List<Track>());
                        entry.Tracks.Add(live);
                    }
                }
            }

            var totalSteps = writesToRun.Count + uncovered.Count;
            var progress = totalSteps >= 6
                ? new ApplyProgress("Applying matches",
                    $"Applying {kept.Count} confirmed online match{(kept.Count == 1 ? "" : "es")}" + (writeToFiles ? " to your library and files." : " to your library."),
                    totalSteps)
                : null;
            try
            {
                var onlineWrittenPaths = new List<string>();
                if (writesToRun.Count > 0)
                {
                    StatusMessage = writeToFiles
                        ? $"Writing album info to {writesToRun.Count} audio file(s)…"
                        : $"Applying matches to {writesToRun.Count} song(s)…";
                    progress?.Report(0, totalSteps, null, phase: writeToFiles ? "Writing files" : "Updating library");

                    await Task.Run(() =>
                    {
                        for (var i = 0; i < writesToRun.Count; i++)
                        {
                            if (progress?.IsCancellationRequested == true)
                            {
                                stopped = true;
                                break;
                            }
                            var (live, artist, album) = writesToRun[i];
                            if (writeToFiles)
                            {
                                if (playingPath != null && string.Equals(live.FilePath, playingPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    // The file is open in the player: keep the library override for now.
                                    try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); }
                                    catch (Exception ex) { ReportPersistenceError("library edits", ex); }
                                    skippedPlaying++;
                                }
                                else
                                {
                                    var edit = new TrackFileEditorService.TagEdit(null, artist, album, null, null, RemoveCover: false);
                                    var (written, _, _) = TrackFileEditorService.WriteTags(live.FilePath, edit);
                                    if (written)
                                    {
                                        wroteTags++;
                                        onlineWrittenPaths.Add(live.FilePath);
                                        try { _db.ClearOverrideFields(live.FilePath, title: false, artist: artist != null, album: album != null); }
                                        catch (Exception ex) { ReportPersistenceError("library edits", ex); }
                                    }
                                    else
                                    {
                                        failedTags++;
                                        try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); }
                                        catch (Exception ex) { ReportPersistenceError("library edits", ex); }
                                    }
                                }
                            }
                            else
                            {
                                try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); savedLibrary++; }
                                catch (Exception ex) { ReportPersistenceError("library edits", ex); }
                            }
                            progress?.Report(i + 1, totalSteps, live.Title,
                                BuildProgressDetails(wroteTags + savedLibrary, 0, skippedPlaying, failedTags),
                                writeToFiles ? "Writing files" : "Updating library");
                        }
                    });

                    if (writeToFiles && onlineWrittenPaths.Count > 0)
                    {
                        _overrides = _db.GetOverrides();
                        await ReloadAfterDirectFileEditsAsync(new Dictionary<string, string>(), onlineWrittenPaths);
                    }
                }

                progress?.Report(writesToRun.Count, totalSteps, null,
                    BuildProgressDetails(wroteTags + savedLibrary, 0, skippedPlaying, failedTags),
                    uncovered.Count > 0 && !stopped ? "Fetching covers" : "Refreshing library");
                await YieldForProgressAsync();

                RecleanLibrary();
                var baseMessage = !writeToFiles
                    ? $"Artist matches applied to {savedLibrary} song{(savedLibrary == 1 ? "" : "s")}."
                    : $"Matches written to {wroteTags} file(s)";
                if (writeToFiles)
                {
                    if (skippedPlaying > 0) baseMessage += $"; {skippedPlaying} playing file(s) kept in Needle only";
                    if (failedTags > 0) baseMessage += $"; {failedTags} couldn't be written (kept in Needle)";
                    baseMessage += ".";
                }
                if (stopped) baseMessage += " Stopped — the remaining matches were skipped.";
                StatusMessage = baseMessage;

                if (uncovered.Count > 0 && !stopped)
                    await FetchCoversAsync(uncovered, writeToFiles, progress, writesToRun.Count, totalSteps);
                else
                    progress?.Finish(baseMessage, stopped: stopped);
            }
            finally
            {
                progress?.Dispose();
            }
        }

        // Covers come after the names, a few at a time, so the library is usable while they arrive.
        private async Task FetchCoversAsync(Dictionary<string, (OnlineRelease Release, List<Track> Tracks)> releases,
            bool writeToFiles = false, ApplyProgress? progress = null, int stepOffset = 0, int totalSteps = 0)
        {
            var queue = new Queue<KeyValuePair<string, (OnlineRelease Release, List<Track> Tracks)>>(releases);
            var flying = new List<(Task<string?> Fetch, List<Track> Tracks)>();
            var done = 0;
            var added = 0;
            var embedded = 0;
            var embeddedPaths = new List<string>();
            var anyCoverEmbedded = false;
            var stopped = false;
            var total = totalSteps > 0 ? totalSteps : stepOffset + releases.Count;
            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            StatusMessage = $"Fetching cover art for {releases.Count} album" + (releases.Count == 1 ? "" : "s") + "…";
            try
            {
                using var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress);
                while (queue.Count > 0 || flying.Count > 0)
                {
                    if (progress?.IsCancellationRequested == true)
                    {
                        stopped = true;
                        break;
                    }
                    while (queue.Count > 0 && flying.Count < 3)
                    {
                        var next = queue.Dequeue();
                        flying.Add((online.DownloadCoverAsync(next.Value.Release,
                            next.Value.Tracks[0].Artist + " - " + next.Value.Tracks[0].Album,
                            progress?.Token ?? System.Threading.CancellationToken.None), next.Value.Tracks));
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
                        await ApplyCoverToLibraryAsync(current.Tracks, path);

                        if (writeToFiles)
                        {
                            byte[]? jpeg = await Task.Run(() => TrackFileEditorService.PrepareCoverJpeg(path));
                            if (jpeg != null)
                            {
                                var edits = new List<(string Path, bool ShouldWrite)>();
                                foreach (var t in current.Tracks)
                                {
                                    var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t;
                                    var pathToWrite = live.FilePath;
                                    if (playingPath != null && string.Equals(pathToWrite, playingPath, StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    edits.Add((pathToWrite, true));
                                }
                                var results = await Task.Run(() => edits.Select(e => (e.Path,
                                    TrackFileEditorService.WriteTags(e.Path,
                                        new TrackFileEditorService.TagEdit(null, null, null, null, jpeg, RemoveCover: false)))).ToList());
                                foreach (var (localPath, ok) in results)
                                {
                                    if (ok.Ok)
                                    {
                                        if (ok.Changed) embeddedPaths.Add(localPath);
                                        embedded++;
                                        anyCoverEmbedded = true;
                                    }
                                }
                            }
                        }
                    }
                    progress?.Report(stepOffset + done, total, current.Tracks[0].Album,
                        $"{added} cover{(added == 1 ? "" : "s")} added", "Fetching covers");
                    if (done % 5 == 0 || done == releases.Count)
                        StatusMessage = $"Cover art {done} of {releases.Count}…";
                }
                if (anyCoverEmbedded)
                    await ReloadAfterDirectFileEditsAsync(new Dictionary<string, string>(), embeddedPaths);
                if (added > 0)
                {
                    RebuildGroups();
                    UpdatePlaylistCovers();
                }
                var coverSummary = added > 0
                    ? $"Cover art added for {added} album" + (added == 1 ? "." : "s.") + (writeToFiles && embedded > 0 ? $" Embedded into {embedded} file(s)." : string.Empty)
                    : string.Empty;
                StatusMessage = coverSummary;
                progress?.Finish(stopped ? "Stopped — remaining covers were not fetched." : coverSummary, stopped: stopped);
            }
            catch (Exception)
            {
                // Covers are a bonus; losing the connection on the way leaves the names in place.
                try
                {
                    var coverSummary = added > 0 ? $"Cover art added for {added} album" + (added == 1 ? "." : "s.") : string.Empty;
                    StatusMessage = coverSummary;
                    progress?.Finish(coverSummary);
                } catch { }
            }
        }

        /// <summary>Persists a fetched cover and decodes its thumbnail off the UI thread.</summary>
        private async Task ApplyCoverToLibraryAsync(IReadOnlyList<Track> tracks, string path)
        {
            var prepared = await Task.Run(() => tracks.Select(t => (Track: t,
                Thumbnail: _artwork.LoadImage(path, 96),
                Large: CurrentTrack != null && string.Equals(CurrentTrack.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)
                    ? _artwork.LoadImage(path, 600) : null)).ToList());
            foreach (var (t, thumb, large) in prepared)
            {
                SetCover(t, path, thumb, large);
            }
        }

        private void SetCover(Track t, string path, BitmapImage? thumbnail = null, BitmapImage? large = null)
        {
            if (t == null) return;
            try { _db.SetArtworkPath(t.FilePath, path); }
            catch (Exception ex) { ReportPersistenceError("cover art", ex); }
            // A rescan can replace Track instances while covers are downloading: always update
            // the live library copy so tiles and rows show the new art without another reload.
            var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)) ?? t;
            live.ArtworkPath = path;
            try { live.Thumbnail = thumbnail ?? _artwork.LoadImage(path, 96); } catch { }
            if (large != null)
                CurrentArtwork = large;
        }
    }
}
