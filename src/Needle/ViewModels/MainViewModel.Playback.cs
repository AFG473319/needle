using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    public sealed partial class MainViewModel
    {

        // Playback, the queue, lyrics and the sleep timer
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
        private int _activeLyricIndex = -1;
        private bool _hasLyrics;
        private bool _isFetchingLyrics;
        private int _trackLoadGeneration;
        private int _lyricsLoadGeneration;
        private int _loadFailureStreak;
        private long _lastLoadTick;
        private int _instantEndStreak;
        private volatile int _stopGeneration;
        private Views.LyricsCacheWindow? _lyricsCacheWindow;
        private System.Threading.CancellationTokenSource? _lyricsCacheStop;
        private int _lyricsCacheGeneration;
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
                    OnPropertyChanged(nameof(HasCurrentAlbum));
                    FetchLyricsCommand?.RaiseCanExecuteChanged();
                    ReloadLyricsCommand?.RaiseCanExecuteChanged();
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public bool HasCurrentTrack => CurrentTrack != null;
        public string CurrentTitle => CurrentTrack?.Title ?? "Nothing playing";
        public string CurrentArtist => CurrentTrack?.Artist ?? "Choose a track to begin";
        public string CurrentAlbum => CurrentTrack?.Album ?? string.Empty;
        /// <summary>Only songs that belong to a real multi-track album offer an album link.</summary>
        public bool HasCurrentAlbum => CurrentTrack != null && Albums.Any(a => a.Tracks.Contains(CurrentTrack));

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
                if (SetProperty(ref _positionSeconds, value))
                    OnPropertyChanged(nameof(PositionText));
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
                var clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : _volume;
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
                    SaveSettingsSafe();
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
                    SaveSettingsSafe();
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
        public bool HasLyrics
        {
            get => _hasLyrics;
            private set
            {
                if (SetProperty(ref _hasLyrics, value))
                    FetchLyricsCommand?.RaiseCanExecuteChanged();
            }
        }

        public bool IsFetchingLyrics
        {
            get => _isFetchingLyrics;
            private set
            {
                if (SetProperty(ref _isFetchingLyrics, value))
                {
                    OnPropertyChanged(nameof(FetchLyricsText));
                    OnPropertyChanged(nameof(ReplaceLyricsText));
                    FetchLyricsCommand?.RaiseCanExecuteChanged();
                    ReloadLyricsCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public string FetchLyricsText => IsFetchingLyrics ? "Finding lyrics…" : "Find lyrics online";
        public string ReplaceLyricsText => IsFetchingLyrics ? "Finding lyrics…" : "Replace lyrics online";

        private string LyricsCacheDirectory => System.IO.Path.Combine(_db.DataDirectory, "lyrics");

        public int ActiveLyricIndex
        {
            get => _activeLyricIndex;
            private set => SetProperty(ref _activeLyricIndex, value);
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

        private void PlayTrackFromContext(Track? track)
        {
            if (track == null) return;
            var context = CurrentPage == NavPage.Playlists && SelectedPlaylist != null && !IsSearching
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
            _loadFailureStreak = 0;
            _instantEndStreak = 0;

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
            PlayQueueTrackAt(idx);
        }

        /// <summary>Index-based variant used by the UI: the same Track object can appear at
        /// several queue positions, and IndexOf would always target the first one.</summary>
        public void PlayQueueTrackAt(int index)
        {
            if (index < 0 || index >= _queue.Items.Count) return;
            var target = _queue.SelectIndex(index);
            if (target != null)
                LoadAndPlay(target, 0, autoPlay: true);
        }

        public void MoveQueueItemAt(int index, int delta)
        {
            var target = index + delta;
            if (index < 0 || target < 0 || target >= _queue.Items.Count) return;
            _queue.MoveItem(index, target);
            SyncQueueObservable();
            SaveQueueState();
        }

        public void RemoveQueueTracksAt(IReadOnlyList<int> indices)
        {
            var sorted = indices.Where(i => i >= 0 && i < _queue.Items.Count)
                                .Distinct().OrderByDescending(i => i).ToList();
            if (sorted.Count == 0) return;
            var removedCurrent = sorted.Contains(_queue.CurrentIndex);
            foreach (var index in sorted)
                _queue.RemoveAt(index);

            SyncQueueObservable();
            if (removedCurrent)
            {
                _history.Flush();
                if (_queue.CurrentTrack != null)
                    LoadAndPlay(_queue.CurrentTrack, 0, autoPlay: IsPlaying);
                else
                {
                    Interlocked.Increment(ref _trackLoadGeneration);
                    Interlocked.Increment(ref _lyricsLoadGeneration);
                    _player.Stop();
                    IsPlaying = false;
                    ClearCurrentPlayback();
                }
            }
            SaveQueueState();
        }

        private void LoadAndPlay(Track track, double initialPosition, bool autoPlay)
        {
            NotifyCurrentQueueIndex();
            MarkPlayingTrack(track);
            CurrentTrack = track;
            Interlocked.Increment(ref _trackLoadGeneration);
            var lyricsGeneration = Interlocked.Increment(ref _lyricsLoadGeneration);
            CurrentArtwork = track.Thumbnail;
            Lyrics.Clear();
            ActiveLyricIndex = -1;
            HasLyrics = false;
            PositionSeconds = initialPosition;
            DurationSeconds = track.DurationSeconds;

            _ = LoadArtworkAndLyricsAsync(track, lyricsGeneration);

            ApplyNormalizationForTrack(track);
            bool ok = _player.Load(track.FilePath, initialPosition, autoPlay);
            if (ok)
            {
                _loadFailureStreak = 0;
                _lastLoadTick = Environment.TickCount64;
                var actualDuration = _player.DurationSeconds;
                if (actualDuration > 0)
                    DurationSeconds = actualDuration;

                if (autoPlay)
                    _history.BeginTrack(track);
            }
            else
            {
                IsPlaying = false;
                _loadFailureStreak++;
                if (autoPlay && _loadFailureStreak < Math.Max(1, QueueTracks.Count))
                {
                    var failedLoadGeneration = _trackLoadGeneration;
                    var failureStopGeneration = _stopGeneration;
                    SafeBeginInvoke(() => SkipAfterLoadFailure(failedLoadGeneration, failureStopGeneration));
                }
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

        private void ClearCurrentPlayback()
        {
            MarkPlayingTrack(null);
            CurrentTrack = null;
            CurrentArtwork = null;
            PositionSeconds = 0;
            DurationSeconds = 0;
            Lyrics.Clear();
            ActiveLyricIndex = -1;
            HasLyrics = false;
        }

        public void TogglePlayPause()
        {
            // Pressing Play (or the play/pause button) during a brief stop fade cancels it
            // immediately instead of being treated as a second Pause.
            if (_player.IsFadingOut)
            {
                _player.CancelFadeOut();
                if (CurrentTrack != null)
                    _history.ResumeTrack(CurrentTrack);
                return;
            }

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
                unchecked { _stopGeneration++; }
                _player.Pause();
                _history.NotifyPaused();
            }
            else if (IsPlaying)
            {
                // The device already ended the track but its end callback is still queued;
                // treat this as a pause so the queued callback cannot advance past it.
                unchecked { _stopGeneration++; }
                _player.Pause();
                IsPlaying = false;
            }
            else
            {
                _player.Play();
                if (CurrentTrack != null)
                    _history.ResumeTrack(CurrentTrack);
            }
        }

        public void Play()
        {
            if (!_player.HasLoadedTrack)
                TogglePlayPause();
            else
            {
                _player.Play();
                if (CurrentTrack != null)
                    _history.ResumeTrack(CurrentTrack);
            }
        }

        public void Pause()
        {
            unchecked { _stopGeneration++; }
            if (_player.IsPlaying)
            {
                _player.Pause();
                _history.NotifyPaused();
            }
            else
            {
                // No PlayStateChanged will follow from an already-stopped device (a natural
                // track end raises only TrackEnded), so clear the flag here; otherwise a
                // queued end callback could leave the UI showing "playing" forever.
                IsPlaying = false;
            }
        }

        public void StopPlayback()
        {
            unchecked { _stopGeneration++; }
            _loadFailureStreak = 0;
            _instantEndStreak = 0;
            _history.Flush();
            _player.Stop();
            PositionSeconds = 0;
        }

        public void SkipNext(bool isAutoAdvance) => SkipNextCore(isAutoAdvance, consumeSleepTimer: true);

        // A track that could not be loaded is skipped with auto-advance semantics (so shuffle
        // respects Repeat Off at the end of the queue) without spending the sleep timer and
        // without repeating the broken track under Repeat One. Skipped entirely when a newer
        // load, stop, or pause has superseded the failure that queued it.
        private void SkipAfterLoadFailure(int loadGeneration, int stopGeneration)
        {
            if (loadGeneration != _trackLoadGeneration || stopGeneration != _stopGeneration)
                return;
            SkipNextCore(isAutoAdvance: true, consumeSleepTimer: false, ignoreRepeatOne: true);
        }

        private void SkipNextCore(bool isAutoAdvance, bool consumeSleepTimer, bool ignoreRepeatOne = false)
        {
            if (consumeSleepTimer && isAutoAdvance && _sleepTimer.ConsumeEndOfTrack())
            {
                SleepTimerOption = SleepTimerOption.Off;
                SleepTimerStatus = string.Empty;
                StopPlayback();
                StatusMessage = "Sleep timer ended playback.";
                return;
            }

            _history.Flush();
            var next = _queue.Next(isAutoAdvance, ignoreRepeatOne);
            if (next != null)
            {
                LoadAndPlay(next, 0, autoPlay: true);
            }
            else
            {
                _player.Stop();
                IsPlaying = false;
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

            _queue.AddManualRange(list);

            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = list.Count == 1 ? $"Playing next: {list[0].Title}" : $"{list.Count} tracks playing next";
        }

        public void AddTracksToQueue(IReadOnlyList<Track> tracks)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            _queue.AddManualRange(list);

            SyncQueueObservable();
            SaveQueueState();
            StatusMessage = list.Count == 1 ? $"Added to queue: {list[0].Title}" : $"{list.Count} tracks added to queue";
        }

        private void RemoveTrackFromQueue(Track? track)
        {
            if (track != null)
                RemoveTracksFromQueue(new[] { track });
        }

        /// <summary>Removes a multi-selection in one pass: loading a new track for every
        /// intermediate removal would replay a string of songs the user never asked for.</summary>
        public void RemoveTracksFromQueue(IReadOnlyList<Track> tracks)
        {
            var remaining = new Dictionary<Track, int>(ReferenceEqualityComparer.Instance);
            foreach (var t in tracks)
                if (t != null) remaining[t] = remaining.GetValueOrDefault(t) + 1;

            var indices = new List<int>();
            for (var i = 0; i < QueueTracks.Count; i++)
            {
                if (!remaining.TryGetValue(QueueTracks[i], out var count) || count <= 0)
                    continue;
                indices.Add(i);
                remaining[QueueTracks[i]] = count - 1;
            }
            RemoveQueueTracksAt(indices);
        }

        private void MoveQueueItemUp(Track? track)
        {
            if (track != null)
                MoveQueueItemAt(QueueTracks.IndexOf(track), -1);
        }

        private void MoveQueueItemDown(Track? track)
        {
            if (track != null)
                MoveQueueItemAt(QueueTracks.IndexOf(track), 1);
        }

        private void ClearQueue()
        {
            Interlocked.Increment(ref _trackLoadGeneration);
            Interlocked.Increment(ref _lyricsLoadGeneration);
            _history.Flush();
            _player.Stop();
            IsPlaying = false;
            MarkPlayingTrack(null);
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
            NotifyCurrentQueueIndex();
        }

        private void RestoreQueueState()
        {
            var state = _db.LoadQueueState();
            if (state.TrackPaths.Count == 0) return;

            var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
                byPath.TryAdd(t.FilePath, t);

            var restored = new List<Track>();
            var restoredFrom = new List<int>();
            for (var i = 0; i < state.TrackPaths.Count; i++)
            {
                if (byPath.TryGetValue(state.TrackPaths[i], out var t))
                {
                    restored.Add(t);
                    restoredFrom.Add(i);
                }
            }

            if (restored.Count == 0) return;
            var idx = restoredFrom.IndexOf(state.CurrentIndex);
            var exactCurrent = idx >= 0;
            if (!exactCurrent)
            {
                // The saved current track is gone: resume at its successor (or the last
                // surviving entry), from the start rather than the saved position.
                idx = restoredFrom.FindIndex(i => i > state.CurrentIndex);
                if (idx < 0)
                    idx = restored.Count - 1;
            }
            var resumePosition = exactCurrent ? state.PositionSeconds : 0;
            var manualFlags = Enumerable.Range(0, restored.Count)
                .Select(i => state.ManualIndices.Contains(restoredFrom[i])).ToList();
            _queue.SetQueue(restored, idx, manualFlags);
            SyncQueueObservable();

            var track = _queue.CurrentTrack;
            if (track != null)
            {
                MarkPlayingTrack(track);
                CurrentTrack = track;
                _pendingRestoredArtwork = track;
                PositionSeconds = resumePosition;
                DurationSeconds = track.DurationSeconds;
                LoadLyrics(track);
                ApplyNormalizationForTrack(track);
                ScheduleRestoredQueueLoad(track, resumePosition);
            }
        }

        private Track? _pendingRestoredArtwork;
        private Track? _restoredQueueTrack;
        private double _restoredQueuePosition;
        private int _restoredQueueGeneration;

        /// <summary>Remembers the restored paused track so the audio device is opened once the
        /// window has painted. The queue, track and position are already visible, and Play
        /// before then loads the track through the normal playback path.</summary>
        private void ScheduleRestoredQueueLoad(Track track, double resumePosition)
        {
            _restoredQueueTrack = track;
            _restoredQueuePosition = resumePosition;
            _restoredQueueGeneration = _trackLoadGeneration;
        }

        /// <summary>Opens the audio device for a restored paused queue, unless playback changed
        /// or started in the meantime.</summary>
        internal void EnsureRestoredQueueLoaded()
        {
            var track = _restoredQueueTrack;
            if (track == null)
                return;
            _restoredQueueTrack = null;
            if (_disposed || IsPlaying || _player.HasLoadedTrack || _restoredQueueGeneration != _trackLoadGeneration)
                return;
            if (!ReferenceEquals(CurrentTrack, track) || !ReferenceEquals(_queue.CurrentTrack, track))
                return;
            if (Math.Abs(PositionSeconds - _restoredQueuePosition) > 0.01)
                return;
            if (!_player.Load(track.FilePath, _restoredQueuePosition, autoPlay: false))
            {
                IsPlaying = false;
                ClearCurrentPlayback();
            }
        }

        public void SaveQueueState()
        {
            try { _db.SaveQueueState(_queue.GetTrackPaths(), _queue.CurrentIndex, PositionSeconds, _queue.ManualFlags); }
            catch (Exception ex) { ReportPersistenceError("queue", ex); }
        }

        /// <summary>Called after a music-folder purge: the saved queue has already been repaired,
        /// so rebuild the in-memory queue and stop anything still playing from the old folder.</summary>
        internal void ResetPlaybackAfterLibraryPurge()
        {
            _history.Flush();
            _player.Stop();
            _queue.Clear();
            SyncQueueObservable();
            Interlocked.Increment(ref _trackLoadGeneration);
            Interlocked.Increment(ref _lyricsLoadGeneration);
            ClearCurrentPlayback();
            RestoreQueueState();
        }


        private async Task LoadArtworkAndLyricsAsync(Track track, int generation)
        {
            BitmapImage? artwork;
            List<LyricLine> parsed;
            try
            {
                var artworkTask = Task.Run(() => BackgroundPriority.Run(() => _artwork.LoadImage(track.ArtworkPath, 600)));
                var lyricsTask = Task.Run(() => BackgroundPriority.Run(() => _lyricsService.LoadLyricsForTrack(track, LyricsCacheDirectory)));
                artwork = await artworkTask;
                parsed = await lyricsTask;
            }
            catch
            {
                return;
            }

            if (generation != Volatile.Read(ref _lyricsLoadGeneration))
                return;

            CurrentArtwork = artwork ?? track.Thumbnail;
            Lyrics.Clear();
            foreach (var line in parsed)
                Lyrics.Add(line);
            HasLyrics = Lyrics.Count > 0;
            UpdateActiveLyric(PositionSeconds);
        }

        private void LoadLyrics(Track track)
        {
            Interlocked.Increment(ref _lyricsLoadGeneration);
            Lyrics.Clear();
            ActiveLyricIndex = -1;
            var parsed = _lyricsService.LoadLyricsForTrack(track, LyricsCacheDirectory);
            foreach (var line in parsed)
                Lyrics.Add(line);
            HasLyrics = Lyrics.Count > 0;
            UpdateActiveLyric(PositionSeconds);
        }

        private static OnlineSongLookup LookupFor(Track track) => new()
        {
            Title = track.Title,
            Artist = track.Artist,
            Album = IsMissing(track.Album) ? string.Empty : track.Album,
            DurationSeconds = track.DurationSeconds,
            TrackNumber = track.TrackNumber
        };

        /// <summary>
        /// The one explicit lyrics lookup: asks LRCLIB about the current song, caches what it
        /// finds under the app data folder (never beside the audio), and shows it right away.
        /// </summary>
        private async System.Threading.Tasks.Task FetchLyricsOnlineAsync()
        {
            var track = CurrentTrack;
            if (track == null || IsFetchingLyrics)
                return;

            IsFetchingLyrics = true;
            try
            {
                using var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress);
                var lookup = LookupFor(track);
                var lyrics = await online.FindLyricsAsync(lookup);
                if (lyrics == null)
                {
                    StatusMessage = "No lyrics found on LRCLIB for this track.";
                    return;
                }
                if (lyrics.Instrumental && lyrics.Text.Length == 0)
                {
                    StatusMessage = "LRCLIB lists this track as instrumental.";
                    return;
                }

                var saved = _lyricsService.SaveLyricsCache(track, lyrics, LyricsCacheDirectory);
                if (saved == null)
                {
                    StatusMessage = "Lyrics were found but could not be saved on this computer.";
                    return;
                }

                if (CurrentTrack == track)
                    LoadLyrics(track);
                // Shown right away even when the song has moved on and this file is not displayed:
                // the cache load on its next play picks the same file up.
                StatusMessage = lyrics.HasSynced ? "Lyrics found and saved on this computer." : "Plain lyrics found and saved on this computer.";
            }
            catch (OnlineLookupFailed ex)
            {
                StatusMessage = ex.Message;
            }
            catch (Exception)
            {
                StatusMessage = "The lyrics lookup did not work this time. Try again in a minute.";
            }
            finally
            {
                IsFetchingLyrics = false;
            }
        }

        /// <summary>
        /// Caches lyrics for every song that has none yet (no .lrc beside the audio, nothing
        /// cached). Runs modeless in the background: one LRCLIB request per distinct song,
        /// through the shared rate gate, so playback is never blocked. Stop and close cancel.
        /// </summary>
        private async Task CacheMissingLyricsAsync()
        {
            if (_lyricsCacheWindow != null)
                return;

            var missing = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _allTracks)
            {
                if (HasLocalLyricsFile(t))
                    continue;
                var duration = double.IsFinite(t.DurationSeconds) ? Math.Round(t.DurationSeconds) : 0;
                var key = t.Artist + "|" + t.Title + "|" + t.Album + "|" + (int)duration;
                if (!missing.ContainsKey(key))
                    missing[key] = t;
            }

            if (missing.Count == 0)
            {
                StatusMessage = "Every song already has lyrics on this computer.";
                return;
            }

            var generation = ++_lyricsCacheGeneration;
            _lyricsCacheStop?.Dispose();
            var stop = new System.Threading.CancellationTokenSource();
            _lyricsCacheStop = stop;
            var token = stop.Token;
            var window = new Views.LyricsCacheWindow(
                $"{missing.Count} song{(missing.Count == 1 ? "" : "s")} ha{(missing.Count == 1 ? "s" : "ve")} no lyrics yet. Needle asks LRCLIB about each one and saves what it finds on this computer.");
            if (Application.Current?.MainWindow is Window mainWindow)
                window.Owner = mainWindow;
            _lyricsCacheWindow = window;
            window.StopRequested += (_, _) =>
            {
                if (generation == _lyricsCacheGeneration)
                {
                    try { stop.Cancel(); } catch (ObjectDisposedException) { }
                }
            };
            window.Closed += (_, _) =>
            {
                if (generation == _lyricsCacheGeneration)
                {
                    try { stop.Cancel(); } catch (ObjectDisposedException) { }
                    _lyricsCacheWindow = null;
                    CacheLyricsCommand.RaiseCanExecuteChanged();
                }
            };
            window.Show();
            CacheLyricsCommand.RaiseCanExecuteChanged();

            var done = 0;
            var cached = 0;
            var notFound = 0;
            var failed = 0;
            var offline = false;
            window.SetProgress(0, missing.Count, 0, 0);

            try
            {
            using (var online = new OnlineMetadataService(OnlineCacheDirectory(), _settings.ProxyAddress))
            {
                foreach (var track in missing.Values)
                {
                    if (token.IsCancellationRequested)
                        break;

                    var lookup = LookupFor(track);
                    OnlineLyrics? lyrics = null;
                    var errored = false;
                    try
                    {
                        lyrics = await online.FindLyricsAsync(lookup, token);
                    }
                    catch (OnlineLookupFailed ex) when (ex.Offline)
                    {
                        offline = true;
                        break;
                    }
                    catch (Exception)
                    {
                        errored = true;
                        failed++;
                    }

                    if (lyrics != null && lyrics.Text.Length > 0)
                    {
                        if (_lyricsService.SaveLyricsCache(track, lyrics, LyricsCacheDirectory) != null)
                            cached++;
                        else
                            failed++;
                    }
                    else if (!errored)
                    {
                        notFound++;
                    }

                    done++;
                    window.SetProgress(done, missing.Count, cached, notFound);
                }
            }
            }
            catch (Exception)
            {
                DisposeLyricsCacheStop(generation);
                window.Finish("Lyrics caching could not start.");
                StatusMessage = "Lyrics caching could not start.";
                return;
            }

            DisposeLyricsCacheStop(generation);
            var summary = token.IsCancellationRequested
                ? $"Stopped — lyrics cached for {cached} song{(cached == 1 ? "" : "s")}."
                : offline
                    ? $"Connection lost — lyrics cached for {cached} of {done} checked song{(done == 1 ? "" : "s")}. Run the pass again for the rest."
                    : $"Lyrics cached for {cached} song{(cached == 1 ? "" : "s")}; {notFound} not found" + (failed > 0 ? $", {failed} could not be saved" : "") + ".";
            window.Finish(summary);
            StatusMessage = summary;
            if (CurrentTrack != null && !token.IsCancellationRequested)
                LoadLyrics(CurrentTrack);
        }

        private void DisposeLyricsCacheStop(int generation)
        {
            if (generation != _lyricsCacheGeneration)
                return;
            _lyricsCacheStop?.Dispose();
            _lyricsCacheStop = null;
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
            SafeBeginInvoke(() =>
            {
                SleepTimerOption = SleepTimerOption.Off;
                SleepTimerStatus = string.Empty;
                Pause();
                StatusMessage = "Sleep timer paused playback.";
            });
        }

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
                    UpdateActiveLyric(pos);
                }

                _savePositionCounter++;
                if (_savePositionCounter >= 20)
                {
                    _savePositionCounter = 0;
                    try { _db.SaveQueuePosition(_queue.CurrentIndex, PositionSeconds); }
                    catch (Exception ex) { ReportPersistenceError("playback position", ex); }
                }
            }
            else
            {
                _history.OnPlaybackTick(false);
            }
        }

        private void SafeBeginInvoke(Action action)
        {
            if (_disposed)
                return;
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed)
                        return;
                    try { action(); } catch { }
                }));
            }
            catch { }
        }

        private void OnPlayerTrackEnded(object? sender, string endedPath)
        {
            var stopGeneration = _stopGeneration;
            var loadGeneration = _trackLoadGeneration;
            SafeBeginInvoke(() =>
            {
                if (stopGeneration != _stopGeneration || loadGeneration != _trackLoadGeneration || !IsPlaying)
                    return;
                if (CurrentTrack == null)
                    return;
                // Drop callbacks for a file other than the loaded one, but allow the old path
                // when the file was renamed mid-playback (the open decoder is the same file).
                if (!string.IsNullOrEmpty(endedPath)
                    && !string.Equals(_player.CurrentFilePath, CurrentTrack.FilePath, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(endedPath, CurrentTrack.FilePath, StringComparison.OrdinalIgnoreCase))
                    return;
                var elapsed = Environment.TickCount64 - _lastLoadTick;
                _instantEndStreak = elapsed < 400 ? _instantEndStreak + 1 : 0;
                if (_instantEndStreak >= Math.Max(3, QueueTracks.Count))
                {
                    _instantEndStreak = 0;
                    Pause();
                    IsPlaying = false;
                    StatusMessage = "Playback stopped: several tracks ended immediately.";
                    return;
                }

                SkipNext(isAutoAdvance: true);
            });
        }

        private void OnPlayerError(object? sender, string message)
        {
            SafeBeginInvoke(() =>
            {
                StatusMessage = message;
            });
        }

        private void OnPlayStateChanged(object? sender, bool isPlaying)
        {
            SafeBeginInvoke(() =>
            {
                IsPlaying = isPlaying;
            });
        }

        private void OnPlayRecorded(object? sender, Track track)
        {
            SafeBeginInvoke(() =>
            {
                var live = _allTracks.FirstOrDefault(t => t.FilePath.Equals(track.FilePath, StringComparison.OrdinalIgnoreCase));
                if (live != null) live.PlayCount++;
                // Refreshing the year list is a database query; do it only when a new year
                // appeared or Wrapped is the visible page.
                var year = DateTime.Now.Year;
                if (CurrentPage == NavPage.Wrapped || !AvailableYears.Contains(year))
                    RefreshWrappedYears();
                if (CurrentPage == NavPage.Wrapped)
                    RefreshWrapped();
                if (CurrentPage == NavPage.Home)
                    RefreshHome();
            });
        }


        private static string FormatSeconds(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                seconds = 0;
            var ts = TimeSpan.FromSeconds(seconds);
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : ts.ToString(@"m\:ss");
        }

    }
}
