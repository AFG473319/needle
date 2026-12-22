using System;
using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Needle.Services
{
    public sealed class AudioPlayerService : IDisposable
    {
        private readonly object _lock = new object();
        private volatile WaveOut? _outputDevice;
        private WaveStream? _reader;
        private VolumeSampleProvider? _volumeProvider;
        private double _volume = 0.75;
        private double _normalizationGain = 1.0;
        private bool _isMuted;
        private volatile bool _isManualStop;
        private volatile bool _disposed;
        private volatile int _deviceGeneration;
        private string? _currentFilePath;

        public event EventHandler<string>? TrackEnded;
        public event EventHandler<string>? PlaybackError;
        public event EventHandler<bool>? PlayStateChanged;

        public string? CurrentFilePath => _currentFilePath;

        /// <summary>Updates the path reported with the end callback when the loaded file is
        /// renamed or moved on disk; the open decoder keeps playing the same file.</summary>
        public void UpdateCurrentFilePath(string newPath)
        {
            lock (_lock)
            {
                if (_reader != null && !string.IsNullOrWhiteSpace(newPath))
                    _currentFilePath = newPath;
            }
        }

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
                if (double.IsFinite(value))
                    _volume = Math.Clamp(value, 0.0, 1.0);
                ApplyVolume();
            }
        }

        /// <summary>Linear per-track loudness gain applied in the float pipeline, so a quiet
        /// song can be turned up past the device volume without clipping (the gain itself is
        /// already capped by the measured peak). 1.0 means no normalization.</summary>
        public double NormalizationGain
        {
            get => _normalizationGain;
            set
            {
                var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 8.0) : 1.0;
                if (Math.Abs(clamped - _normalizationGain) < 1e-9) return;
                _normalizationGain = clamped;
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
            if (_disposed)
                return false;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                lock (_lock)
                {
                    if (!_disposed)
                        DisposeCurrentLocked();
                }
                PlaybackError?.Invoke(this, $"File not found: {Path.GetFileName(filePath)}");
                PlayStateChanged?.Invoke(this, false);
                return false;
            }

            var loaded = false;
            var started = false;
            string? error = null;
            lock (_lock)
            {
                if (_disposed)
                    return false;
                DisposeCurrentLocked();

                WaveStream? reader = null;
                WaveOut? output = null;
                try
                {
                    reader = CreateReader(filePath);
                    var volumeProvider = new VolumeSampleProvider(reader.ToSampleProvider())
                    {
                        Volume = (float)_normalizationGain
                    };
                    output = new WaveOut { BufferMilliseconds = 150 };
                    output.PlaybackStopped += OnPlaybackStopped;
                    output.Init(volumeProvider);

                    _reader = reader;
                    _volumeProvider = volumeProvider;
                    _outputDevice = output;
                    _currentFilePath = filePath;
                    _isManualStop = false;
                    unchecked { _deviceGeneration++; }

                    ApplyVolumeLocked();

                    if (double.IsFinite(initialPositionSeconds) && initialPositionSeconds > 0
                        && reader.TotalTime.TotalSeconds > 1)
                    {
                        // A corrupt or VBR file can refuse the seek; play from the start instead
                        // of throwing away an otherwise playable track.
                        try
                        {
                            var clamped = Math.Clamp(initialPositionSeconds, 0, reader.TotalTime.TotalSeconds - 0.5);
                            reader.CurrentTime = TimeSpan.FromSeconds(clamped);
                        }
                        catch { }
                    }

                    if (autoPlay)
                    {
                        output.Play();
                        started = true;
                    }
                    loaded = true;
                }
                catch (Exception ex)
                {
                    // Dispose locals that were never adopted by the fields (e.g. Init failed) to avoid leaks.
                    if (output != null && !ReferenceEquals(_outputDevice, output))
                    {
                        try { output.PlaybackStopped -= OnPlaybackStopped; } catch { }
                        try { output.Dispose(); } catch { }
                    }
                    if (reader != null && !ReferenceEquals(_reader, reader))
                    {
                        try { reader.Dispose(); } catch { }
                    }
                    DisposeCurrentLocked();
                    error = $"Unable to play \"{Path.GetFileName(filePath)}\": {ex.Message}";
                }
            }

            // Never raise events under _lock: a subscriber must be able to call back into
            // IsPlaying, Stop or Dispose without deadlocking.
            if (error != null)
                PlaybackError?.Invoke(this, error);
            if (loaded || error != null)
                PlayStateChanged?.Invoke(this, started);
            return loaded;
        }

        internal static WaveStream CreateReader(string filePath)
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
                        // A queued PlaybackStopped from a preceding Stop() must not fire
                        // TrackEnded once playback has been restarted on the same device.
                        if (_isManualStop)
                            unchecked { _deviceGeneration++; }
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
                unchecked { _deviceGeneration++; }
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
                var level = double.IsFinite(_volume) ? Math.Clamp(_volume, 0.0, 1.0) : 0.75;
                _outputDevice.Volume = _isMuted ? 0f : (float)level;
                if (_volumeProvider != null)
                    _volumeProvider.Volume = (float)_normalizationGain;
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
            var generation = _deviceGeneration;
            var device = _outputDevice;
            var endedPath = _currentFilePath;
            if (!ReferenceEquals(sender, device) || _disposed)
                return;

            if (e.Exception != null)
            {
                if (generation != _deviceGeneration || _disposed || !ReferenceEquals(_outputDevice, device))
                    return;
                PlaybackError?.Invoke(this, $"Playback interrupted: {e.Exception.Message}");
                PlayStateChanged?.Invoke(this, false);
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    lock (_lock)
                    {
                        if (_disposed || generation != _deviceGeneration)
                            return;
                        if (!ReferenceEquals(_outputDevice, device))
                            return;
                        bool stillPlaying;
                        try { stillPlaying = device?.PlaybackState == PlaybackState.Playing; }
                        catch { stillPlaying = false; }
                        if (!stillPlaying)
                            DisposeCurrentLocked();
                    }
                });
                return;
            }

            if (!_isManualStop && !_disposed && generation == _deviceGeneration && ReferenceEquals(_outputDevice, device))
                TrackEnded?.Invoke(this, endedPath ?? string.Empty);
        }

        private void DisposeCurrentLocked()
        {
            unchecked { _deviceGeneration++; }
            _isManualStop = true;
            if (_outputDevice != null)
            {
                _outputDevice.PlaybackStopped -= OnPlaybackStopped;
                try { _outputDevice.Stop(); } catch { }
                try { _outputDevice.Dispose(); } catch { }
                _outputDevice = null;
            }

            _volumeProvider = null;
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
                _disposed = true;
                unchecked { _deviceGeneration++; }
                DisposeCurrentLocked();
            }
        }
    }
}
