using System;
using Needle.Models;

namespace Needle.Services
{
    public sealed class ListeningHistoryService
    {
        private readonly DatabaseService _db;
        private Track? _activeTrack;
        private double _listenedSeconds;
        private bool _logged;
        private bool _flushing;
        private DateTime? _lastTickUtc;

        public event EventHandler<Track>? PlayRecorded;

        /// <summary>Raised when a play could not be saved so the UI can surface the failure.</summary>
        public event EventHandler<Exception>? SaveFailed;

        public ListeningHistoryService(DatabaseService db)
        {
            _db = db;
        }

        public void BeginTrack(Track track)
        {
            Flush();
            _activeTrack = track;
            _listenedSeconds = 0;
            _logged = false;
            _lastTickUtc = null;
        }

        public void OnPlaybackTick(bool isPlaying)
        {
            var now = DateTime.UtcNow;
            if (_activeTrack == null || !isPlaying)
            {
                _lastTickUtc = null;
                return;
            }

            if (_lastTickUtc.HasValue)
            {
                var delta = (now - _lastTickUtc.Value).TotalSeconds;
                // Ignore large wall-clock jumps (e.g., sleep/hibernate).
                if (delta > 0 && delta < 3.0)
                {
                    _listenedSeconds += delta;
                }
            }

            _lastTickUtc = now;
        }

        public void NotifyPaused()
        {
            _lastTickUtc = null;
        }

        public void NotifySeeked()
        {
            // Reset wall-clock anchor so seeks never count as listened time.
            _lastTickUtc = null;
        }

        /// <summary>Re-points the active listen at the fresh Track instance created by a rescan,
        /// preserving the accumulated listening time so one play is not split or counted twice.</summary>
        public void UpdateActiveTrack(Track track)
        {
            if (_activeTrack == null)
                return;
            _activeTrack = track;
            // The track may have been renamed; never count the pause during the rescan.
            _lastTickUtc = null;
        }

        public void ResumeTrack(Track track)
        {
            if (_activeTrack != null && !_logged && ReferenceEquals(_activeTrack, track))
            {
                _lastTickUtc = null;
                return;
            }

            BeginTrack(track);
        }

        public void Flush()
        {
            // A PlayRecorded handler may start the next track; that nested Flush must be a no-op.
            if (_flushing)
                return;

            if (_activeTrack == null || _logged)
            {
                ClearActive();
                return;
            }

            _flushing = true;
            var track = _activeTrack;
            var finished = false;
            try
            {
                var duration = double.IsFinite(track.DurationSeconds) && track.DurationSeconds > 0
                    ? track.DurationSeconds
                    : 0;
                var listened = double.IsFinite(_listenedSeconds) && _listenedSeconds > 0 ? _listenedSeconds : 0;
                var threshold = duration > 0 && duration < 60
                    ? duration * 0.5
                    : 30.0;

                if (listened >= threshold && listened > 0.5)
                {
                    var entry = new PlayHistoryEntry
                    {
                        TrackPath = track.FilePath,
                        Title = track.Title,
                        Artist = track.Artist,
                        Album = track.Album,
                        DurationSeconds = duration,
                        ListenedSeconds = Math.Round(Math.Min(listened, duration > 0 ? duration * 1.25 : listened), 2),
                        PlayedAtUtc = DateTime.UtcNow
                    };

                    try
                    {
                        _db.RecordPlay(entry);
                    }
                    catch (Exception ex)
                    {
                        // Keep the active listen so a later Flush can retry it instead of
                        // silently dropping the play.
                        SaveFailed?.Invoke(this, ex);
                        return;
                    }
                    _logged = true;
                    finished = true;
                    try { PlayRecorded?.Invoke(this, track); } catch { }
                }
                else
                {
                    finished = true;
                }
            }
            finally
            {
                _flushing = false;
                // Only reset if the play was saved and the handler did not already move to another track.
                if (finished && ReferenceEquals(_activeTrack, track))
                    ClearActive();
            }
        }

        private void ClearActive()
        {
            _activeTrack = null;
            _listenedSeconds = 0;
            _lastTickUtc = null;
        }
    }
}
