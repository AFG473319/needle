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
        private DateTime? _lastTickUtc;

        public event EventHandler<Track>? PlayRecorded;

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
            if (_activeTrack == null || _logged)
            {
                _activeTrack = null;
                _listenedSeconds = 0;
                _lastTickUtc = null;
                return;
            }

            try
            {
                var duration = Math.Max(0, _activeTrack.DurationSeconds);
                var threshold = duration > 0 && duration < 60
                    ? duration * 0.5
                    : 30.0;

                if (_listenedSeconds >= threshold && _listenedSeconds > 0.5)
                {
                    var entry = new PlayHistoryEntry
                    {
                        TrackPath = _activeTrack.FilePath,
                        Title = _activeTrack.Title,
                        Artist = _activeTrack.Artist,
                        Album = _activeTrack.Album,
                        DurationSeconds = duration,
                        ListenedSeconds = Math.Round(Math.Min(_listenedSeconds, duration > 0 ? duration * 1.25 : _listenedSeconds), 2),
                        PlayedAtUtc = DateTime.UtcNow
                    };

                    _db.RecordPlay(entry);
                    _logged = true;
                    PlayRecorded?.Invoke(this, _activeTrack);
                }
            }
            catch
            {
                // History is best-effort: a database failure must never break playback or shutdown.
            }
            finally
            {
                _activeTrack = null;
                _listenedSeconds = 0;
                _lastTickUtc = null;
            }
        }
    }
}
