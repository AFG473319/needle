using System;
using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;

namespace Needle.Services
{
    public sealed class AudioPlayerService : IDisposable
    {
        private readonly object _lock = new object();
        private volatile WaveOut? _outputDevice;
        private WaveStream? _reader;
        private double _volume = 0.75;
        private bool _isMuted;
        private volatile bool _isManualStop;
        private string? _currentFilePath;

        public event EventHandler? TrackEnded;
        public event EventHandler<string>? PlaybackError;
        public event EventHandler<bool>? PlayStateChanged;

        public string? CurrentFilePath => _currentFilePath;

        public bool IsPlaying
        {
            get
            {
                lock (_lock)
                {
                    return _outputDevice?.PlaybackState == PlaybackState.Playing;
                }
            }
        }

        public bool HasLoadedTrack
        {
            get
            {
                lock (_lock)
                {
                    return _reader != null && _outputDevice != null;
                }
            }
        }

        public double Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0.0, 1.0);
                ApplyVolume();
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                ApplyVolume();
            }
        }

        public double PositionSeconds
        {
            get
            {
                lock (_lock)
                {
                    if (_reader == null) return 0;
                    try { return Math.Max(0, _reader.CurrentTime.TotalSeconds); }
                    catch { return 0; }
                }
            }
        }

        public double DurationSeconds
        {
            get
            {
                lock (_lock)
                {
                    if (_reader == null) return 0;
                    try { return Math.Max(0, _reader.TotalTime.TotalSeconds); }
                    catch { return 0; }
                }
            }
        }

        public bool Load(string filePath, double initialPositionSeconds = 0, bool autoPlay = true)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                PlaybackError?.Invoke(this, $"File not found: {Path.GetFileName(filePath)}");
                return false;
            }

            lock (_lock)
            {
                DisposeCurrentLocked();

                try
                {
                    var reader = CreateReader(filePath);
                    var output = new WaveOut { BufferMilliseconds = 150 };
                    output.PlaybackStopped += OnPlaybackStopped;
                    output.Init(reader);

                    _reader = reader;
                    _outputDevice = output;
                    _currentFilePath = filePath;
                    _isManualStop = false;

                    ApplyVolumeLocked();

                    if (initialPositionSeconds > 0 && reader.TotalTime.TotalSeconds > 1)
                    {
                        var clamped = Math.Clamp(initialPositionSeconds, 0, reader.TotalTime.TotalSeconds - 0.5);
                        reader.CurrentTime = TimeSpan.FromSeconds(clamped);
                    }

                    if (autoPlay)
                    {
                        output.Play();
                        PlayStateChanged?.Invoke(this, true);
                    }
                    else
                    {
                        PlayStateChanged?.Invoke(this, false);
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    DisposeCurrentLocked();
                    PlaybackError?.Invoke(this, $"Unable to play \"{Path.GetFileName(filePath)}\": {ex.Message}");
                    PlayStateChanged?.Invoke(this, false);
                    return false;
                }
            }
        }

        private static WaveStream CreateReader(string filePath)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".ogg")
                return new VorbisWaveReader(filePath);

            try
            {
                return new AudioFileReader(filePath);
            }
            catch
            {
                // Fallback to Windows Media Foundation for formats such as FLAC/M4A/AAC.
                return new MediaFoundationReader(filePath);
            }
        }

        public void Play()
        {
            string? error = null;
            var changed = false;
            lock (_lock)
            {
                if (_outputDevice == null) return;
                try
                {
                    if (_outputDevice.PlaybackState != PlaybackState.Playing)
                    {
                        _isManualStop = false;
                        _outputDevice.Play();
                        changed = true;
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    DisposeCurrentLocked();
                }
            }

            if (error != null)
            {
                PlaybackError?.Invoke(this, $"Playback interrupted: {error}");
                PlayStateChanged?.Invoke(this, false);
            }
            else if (changed)
            {
                PlayStateChanged?.Invoke(this, true);
            }
        }

        public void Pause()
        {
            string? error = null;
            var changed = false;
            lock (_lock)
            {
                if (_outputDevice == null) return;
                try
                {
                    if (_outputDevice.PlaybackState == PlaybackState.Playing)
                    {
                        _outputDevice.Pause();
                        changed = true;
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    DisposeCurrentLocked();
                }
            }

            if (error != null)
            {
                PlaybackError?.Invoke(this, $"Playback interrupted: {error}");
                PlayStateChanged?.Invoke(this, false);
            }
            else if (changed)
            {
                PlayStateChanged?.Invoke(this, false);
            }
        }

        public void TogglePlayPause()
        {
            if (IsPlaying) Pause();
            else Play();
        }

        public void Seek(double seconds)
        {
            lock (_lock)
            {
                if (_reader == null) return;
                try
                {
                    var max = Math.Max(0, _reader.TotalTime.TotalSeconds - 0.1);
                    var target = Math.Clamp(seconds, 0, max);
                    _reader.CurrentTime = TimeSpan.FromSeconds(target);
                }
                catch
                {
                    // Ignore seek errors on streams that report inaccurate lengths.
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _isManualStop = true;
                try { _outputDevice?.Stop(); } catch { }
                if (_reader != null)
                {
                    try { _reader.CurrentTime = TimeSpan.Zero; } catch { }
                }
            }
            PlayStateChanged?.Invoke(this, false);
        }

        private void ApplyVolume()
        {
            lock (_lock)
            {
                ApplyVolumeLocked();
            }
        }

        private void ApplyVolumeLocked()
        {
            if (_outputDevice == null) return;
            try
            {
                _outputDevice.Volume = _isMuted ? 0f : (float)Math.Clamp(_volume, 0.0, 1.0);
            }
            catch
            {
                // Device may have been invalidated.
            }
        }

        private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
        {
            // Runs on the NAudio playback thread: never block on _lock here, or a
            // concurrent Stop/Dispose on the UI thread can deadlock with this callback.
            var device = _outputDevice;
            if (!ReferenceEquals(sender, device))
                return;

            if (e.Exception != null)
            {
                PlaybackError?.Invoke(this, $"Playback interrupted: {e.Exception.Message}");
                PlayStateChanged?.Invoke(this, false);
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    lock (_lock)
                    {
                        if (ReferenceEquals(_outputDevice, device))
                            DisposeCurrentLocked();
                    }
                });
                return;
            }

            if (!_isManualStop)
                TrackEnded?.Invoke(this, EventArgs.Empty);
        }

        private void DisposeCurrentLocked()
        {
            _isManualStop = true;
            if (_outputDevice != null)
            {
                _outputDevice.PlaybackStopped -= OnPlaybackStopped;
                try { _outputDevice.Stop(); } catch { }
                try { _outputDevice.Dispose(); } catch { }
                _outputDevice = null;
            }

            if (_reader != null)
            {
                try { _reader.Dispose(); } catch { }
                _reader = null;
            }

            _currentFilePath = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                DisposeCurrentLocked();
            }
        }
    }
}
