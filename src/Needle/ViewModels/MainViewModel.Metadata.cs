using System;
using System.Collections.Generic;
using System.IO;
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
        public RelayCommand IdentifyArtistsOnlineCommand { get; private set; } = null!;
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
            IdentifyArtistsOnlineCommand = new RelayCommand(() => IdentifyArtistsOnline(_allTracks.Where(NeedsInfo).ToList()));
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

        public void EditTracks(IReadOnlyList<Track> tracks)
        {
            if (tracks.Count == 0) return;
            _pendingCover = null;
            var first = tracks[0];
            var one = tracks.Count == 1;
            _deferredOnlineLookup = null;
            var dialog = new Views.EditDialog(
                one ? "Edit info" : $"Edit {tracks.Count} tracks",
                one ? first.Title : null, first.Artist, first.Album);
            if (Application.Current?.MainWindow is Window mainWindow)
                dialog.Owner = mainWindow;
            dialog.OnlineRequested += () => LookUpOnline(dialog, tracks);
            var accepted = dialog.ShowDialog() == true;
            var deferred = _deferredOnlineLookup;
            _deferredOnlineLookup = null;

            // A multi-track lookup is library-wide and modeless. Starting it here would leave it
            // behind this modal dialog, so open it only after the dialog has closed.
            if (deferred != null)
            {
                if (accepted)
                {
                    ApplyEditResult(tracks, dialog.Choice, _pendingCover);
                    IdentifyArtistsOnline(deferred);
                }
                else
                    _pendingCover = null;
                return;
            }

            if (!accepted)
            {
                _pendingCover = null;
                return;
            }

            var result = dialog.Choice;
            if (result == null)
            {
                _pendingCover = null;
                return;
            }
            ApplyEditResult(tracks, result, _pendingCover);
        }

        private void ApplyEditResult(IReadOnlyList<Track> tracks, Views.EditDialog.Outcome? result, string? cover)
        {
            _pendingCover = null;
            if (result == null) return;
            if (result.Reset)
                cover = null;

            var wrote = 0;
            var failed = 0;
            var skippedPlaying = 0;
            // Rewriting a file that NAudio currently has open risks a truncated read or a
            // spurious write failure. The SQLite override still applies immediately.
            var playingPath = _player.HasLoadedTrack ? _player.CurrentFilePath : null;
            foreach (var original in tracks)
            {
                try
                {
                    // A watcher rescan (including rename adoption) can run while this modal
                    // dialog is open; target the current path/instance, not the captured one.
                    var path = _lastAdoptedPaths.TryGetValue(original.FilePath, out var adopted) ? adopted : original.FilePath;
                    var t = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    if (t == null) continue;

                    var tags = EffectiveTagsBeforeEdit(t);
                    if (result.Reset) _db.SaveOverride(t.FilePath, null);
                    else
                    {
                        // An empty title or artist box falls back to the file name or unknown label.
                        // An empty album box is different: it means "no album", which is valid.
                        var title = result.Title;
                        if (title != null && string.IsNullOrWhiteSpace(title))
                            title = string.IsNullOrWhiteSpace(Path2.GetFileNameWithoutExtension(t.FilePath)) ? "Unknown Title" : Path2.GetFileNameWithoutExtension(t.FilePath);
                        var artist = result.Artist;
                        if (artist != null && string.IsNullOrWhiteSpace(artist))
                            artist = "Unknown Artist";
                        var album = result.Album == null ? null : NormalizeAlbum(result.Album);
                        // Only fields the dialog actually changed become overrides; untouched
                        // fields stay null so raw/cleaned tags continue to drive them.
                        var updated = new DatabaseService.Override(title, artist, album);
                        if (updated.Title != null || updated.Artist != null || updated.Album != null)
                            _db.SaveOverride(t.FilePath, updated);
                        if (result.WriteToFiles)
                        {
                            if (playingPath != null && string.Equals(t.FilePath, playingPath, StringComparison.OrdinalIgnoreCase))
                                skippedPlaying++;
                            else if (WriteTags(t, new DatabaseService.Override(
                                updated.Title ?? tags.Title, updated.Artist ?? tags.Artist, updated.Album ?? tags.Album))) wrote++;
                            else failed++;
                        }
                    }
                }
                catch { failed++; }
            }

            if (cover != null)
                foreach (var original in tracks)
                {
                    var path = _lastAdoptedPaths.TryGetValue(original.FilePath, out var adopted) ? adopted : original.FilePath;
                    var live = _allTracks.FirstOrDefault(x => string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
                    if (live != null) SetCover(live, cover);
                }

            RecleanLibrary();
            OnPropertyChanged(nameof(PageTitle));
            NotifyCurrentTrackChanged();

            // Editing the current track must show up in the player bar immediately; it still
            // holds its own Track instance, which may not be the library's copy.
            if (CurrentTrack != null)
            {
                var live = _allTracks.FirstOrDefault(t => string.Equals(t.FilePath, CurrentTrack.FilePath, StringComparison.OrdinalIgnoreCase));
                if (live != null && !ReferenceEquals(live, CurrentTrack))
                    CurrentTrack = live;
                else
                {
                    OnPropertyChanged(nameof(CurrentTitle));
                    OnPropertyChanged(nameof(CurrentArtist));
                    OnPropertyChanged(nameof(CurrentAlbum));
                }
            }

            StatusMessage = failed > 0
                ? $"{failed} file(s) could not be changed (read-only or unsupported). The library was updated anyway."
                : skippedPlaying > 0
                    ? $"Saved. Tags written to {wrote} file(s); {skippedPlaying} playing file(s) were left untouched."
                    : wrote > 0 ? $"Saved. Tags written to {wrote} file(s)." : "Info updated.";
        }

        private DatabaseService.Override EffectiveTagsBeforeEdit(Track t) => new(t.Title, t.Artist, t.Album);

        // The opt-in path: tag fields only, and only when the file can be opened for writing.
        private static bool WriteTags(Track t, DatabaseService.Override tags)
        {
            try
            {
                if (string.IsNullOrEmpty(t.FilePath) || !System.IO.File.Exists(t.FilePath)) return false;
                using var file = TagLib.File.Create(t.FilePath);
                file.Tag.Title = tags.Title;
                file.Tag.Performers = string.IsNullOrWhiteSpace(tags.Artist) || tags.Artist == "Unknown Artist" ? Array.Empty<string>() : new[] { tags.Artist };
                file.Tag.Album = NormalizeAlbum(tags.Album);
                file.Save();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private string? _pendingCover;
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
            // Only a missing artist and an existing album tag are filled from the release.
            // Songs without an album never gain one from an online match.
            var artist = IsMissing(dialog.Artist) ? release.Artist : dialog.Artist;
            var album = HasAlbumTag(track)
                && (string.IsNullOrWhiteSpace(dialog.Album) || dialog.Album.Trim() == track.Album.Trim())
                && !string.IsNullOrWhiteSpace(release.Title)
                    ? release.Title.Trim()
                    : dialog.Album;
            dialog.ApplyLookup(artist, album, null);
            _pendingCover = window.CoverPath;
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

        /// <summary>Old lookups often tagged each single with its own title as the album name.</summary>
        private static bool HasSingleSongAlbumTag(Track t)
        {
            var album = NormalizeAlbum(t.Album);
            return album.Length > 0 && album.Equals(t.Title.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public bool HasSingleAlbumTags => _allTracks.Any(HasSingleSongAlbumTag);
        public string SingleAlbumText
        {
            get
            {
                var count = _allTracks.Count(HasSingleSongAlbumTag);
                return count == 0
                    ? "No one-song album tags left to clear."
                    : $"{count} song{(count == 1 ? " has" : "s have")} an album tag matching the song title. Clearing updates the library only; audio files are never changed.";
            }
        }

        /// <summary>
        /// Clears leftover "album = song title" tags through SQLite overrides only. The audio files keep
        /// their own tags, so Reset in Edit info can bring an individual one back.
        /// </summary>
        private void ClearSingleAlbumTags()
        {
            var targets = _allTracks.Where(HasSingleSongAlbumTag).ToList();
            if (targets.Count == 0)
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
            UpdatePlaylistCovers();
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
        public void IdentifyArtistsOnline(IReadOnlyList<Track> tracks)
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
            window.ApplyRequested += (_, _) => ApplyOnlineFixItems(items);
            // Closing cancels the pass; dispose the HTTP client only once its tasks have ended.
            window.Closed += async (_, _) =>
            {
                _onlineFixWindow = null;
                await window.WaitForActivePassAsync();
                online.Dispose();
            };
            window.Show();
        }

        private void ApplyOnlineFixItems(List<OnlineFixItem> items)
        {
            var kept = items.Where(i => i.Checked && i.Release != null).ToList();
            if (kept.Count == 0) return;

            var changed = 0;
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
                    try { _db.SaveOverride(live.FilePath, new DatabaseService.Override(null, artist, album)); }
                    catch { continue; }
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

            RecleanLibrary();
            StatusMessage = $"Artist matches applied to {changed} song" + (changed == 1 ? "." : "s.");
            if (uncovered.Count > 0) _ = FetchCoversAsync(uncovered);
        }

        // Covers come after the names, a few at a time, so the library is usable while they arrive.
        private async Task FetchCoversAsync(Dictionary<string, (OnlineRelease Release, List<Track> Tracks)> releases)
        {
            var queue = new Queue<KeyValuePair<string, (OnlineRelease Release, List<Track> Tracks)>>(releases);
            var flying = new List<(Task<string?> Fetch, List<Track> Tracks)>();
            var done = 0;
            var added = 0;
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
                    }
                    if (done % 5 == 0 || done == releases.Count)
                        StatusMessage = $"Cover art {done} of {releases.Count}…";
                }
                if (added > 0)
                {
                    RebuildGroups();
                    UpdatePlaylistCovers();
                }
                StatusMessage = added > 0 ? $"Cover art added for {added} album" + (added == 1 ? "." : "s.") : string.Empty;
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
