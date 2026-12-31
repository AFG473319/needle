using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Needle.Services
{
    public sealed class AudioPlayerService : IDisposable
    {
        /// <summary>A brief fade on pause/stop so ending a song never clicks or cuts abruptly.</summary>
        private const int FadeOutMilliseconds = 150;

        private readonly object _lock = new object();
        private volatile WaveOut? _outputDevice;
        private WaveStream? _reader;
        private PrefetchingSampleProvider? _prefetch;
        private VolumeSampleProvider? _volumeProvider;
        private PeakLimiterSampleProvider? _limiter;
        private double _volume = 0.75;
        private double _normalizationGain = 1.0;
        private bool _isMuted;
        private volatile bool _isManualStop;
        private volatile bool _disposed;
        private volatile bool _fadeActive;
        private int _fadeGeneration;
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

        /// <summary>True while the short pause/stop fade is still ramping down.</summary>
        public bool IsFadingOut => _fadeActive;

        /// <summary>Cancels a running fade and brings the volume straight back (e.g. pressing Play again).</summary>
        public void CancelFadeOut()
        {
            lock (_lock)
                CancelFadeLocked(restoreVolume: true);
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
        /// song can be turned up past the device volume; a limiter after it keeps boosted
        /// peaks under the ceiling. 1.0 means no normalization.</summary>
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
                    if (_prefetch == null) return 0;
                    try { return Math.Max(0, _prefetch.PositionSeconds); }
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
                PrefetchingSampleProvider? prefetch = null;
                WaveOut? output = null;
                try
                {
                    reader = CreateReader(filePath);

                    var startSeconds = 0.0;
                    if (double.IsFinite(initialPositionSeconds) && initialPositionSeconds > 0)
                    {
                        // A corrupt or VBR file can report a bogus length; play from the start
                        // instead of throwing away an otherwise playable track.
                        try
                        {
                            if (reader.TotalTime.TotalSeconds > 1)
                                startSeconds = Math.Clamp(initialPositionSeconds, 0, reader.TotalTime.TotalSeconds - 0.5);
                        }
                        catch { }
                    }

                    // Decode ahead on a high-priority thread so the device thread only copies
                    // samples and never starves under heavy CPU or disk load.
                    prefetch = new PrefetchingSampleProvider(reader, startSeconds);
                    var volumeProvider = new VolumeSampleProvider(prefetch)
                    {
                        Volume = (float)_normalizationGain
                    };
                    var limiter = new PeakLimiterSampleProvider(volumeProvider, LimiterCeilingDb);
                    // A deeper device buffer rides out scheduler stalls and GC pauses.
                    output = new WaveOut { BufferMilliseconds = 200, NumberOfBuffers = 4 };
                    output.PlaybackStopped += OnPlaybackStopped;
                    output.Init(limiter);

                    _reader = reader;
                    _prefetch = prefetch;
                    _volumeProvider = volumeProvider;
                    _limiter = limiter;
                    _outputDevice = output;
                    _currentFilePath = filePath;
                    _isManualStop = false;
                    unchecked { _deviceGeneration++; }

                    ApplyVolumeLocked();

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
                    if (prefetch != null && !ReferenceEquals(_prefetch, prefetch))
                    {
                        try { prefetch.Dispose(); } catch { }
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
                    CancelFadeLocked(restoreVolume: true);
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
                var device = _outputDevice;
                if (device == null) return;
                try
                {
                    if (device.PlaybackState == PlaybackState.Playing)
                    {
                        if (!TryStartFadeOutLocked(device, stop: false, out error))
                        {
                            device.Pause();
                            changed = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    DisposeCurrentLocked();
                }
            }

            // When a fade is running, its completion raises PlayStateChanged(false).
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
                if (_reader == null || _prefetch == null) return;
                try
                {
                    var max = Math.Max(0, _reader.TotalTime.TotalSeconds - 0.1);
                    var target = Math.Clamp(seconds, 0, max);
                    _prefetch.Seek(TimeSpan.FromSeconds(target));
                }
                catch
                {
                    // Ignore seek errors on streams that report inaccurate lengths.
                }
            }
        }

        public void Stop()
        {
            var fadeStarted = false;
            lock (_lock)
            {
                unchecked { _deviceGeneration++; }
                _isManualStop = true;
                var device = _outputDevice;
                // Reset the reported position at once; WaveOut's queued buffers keep the
                // remaining audio fading out smoothly.
                try { _prefetch?.Seek(TimeSpan.Zero); } catch { }
                fadeStarted = TryStartFadeOutLocked(device, stop: true, out _);
                if (!fadeStarted)
                {
                    try { device?.Stop(); } catch { }
                    try { _prefetch?.Seek(TimeSpan.Zero); } catch { }
                    ApplyVolumeLocked();
                }
            }
            // When a fade is running, its completion raises PlayStateChanged(false).
            if (!fadeStarted)
                PlayStateChanged?.Invoke(this, false);
        }

        private void ApplyVolume()
        {
            lock (_lock)
            {
                ApplyVolumeLocked();
            }
        }

        /// <summary>Only a boost needs peak limiting; cut and unnormalized playback pass
        /// through untouched up to full scale.</summary>
        private double LimiterCeilingDb => _normalizationGain > 1.0 + 1e-9 ? LoudnessService.PeakCeilingDb : 0.0;

        private void ApplyVolumeLocked()
        {
            if (_outputDevice == null) return;
            try
            {
                var level = double.IsFinite(_volume) ? Math.Clamp(_volume, 0.0, 1.0) : 0.75;
                // A running fade owns the device volume until it finishes or is cancelled.
                if (!_fadeActive)
                    _outputDevice.Volume = _isMuted ? 0f : (float)level;
                if (_volumeProvider != null)
                    _volumeProvider.Volume = (float)_normalizationGain;
                if (_limiter != null)
                    _limiter.CeilingDb = LimiterCeilingDb;
            }
            catch
            {
                // Device may have been invalidated.
            }
        }

        /// <summary>Ramps the current device down on a background thread so the UI never waits for
        /// the fade. Returns false when there is nothing to fade, so the caller stops immediately.</summary>
        private bool TryStartFadeOutLocked(WaveOut? device, bool stop, out string? error)
        {
            error = null;
            CancelFadeLocked(restoreVolume: false);
            if (device == null || !ReferenceEquals(_outputDevice, device)
                || device.PlaybackState != PlaybackState.Playing)
                return false;

            float startVolume;
            try { startVolume = device.Volume; }
            catch { return false; }
            if (startVolume <= 0.001f) return false;

            var deviceGeneration = _deviceGeneration;
            var fadeGeneration = ++_fadeGeneration;
            _fadeActive = true;
            _ = Task.Run(() => RunFadeOut(device, deviceGeneration, fadeGeneration, startVolume, stop));
            return true;
        }

        private void RunFadeOut(WaveOut device, int deviceGeneration, int fadeGeneration, float startVolume, bool stop)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < FadeOutMilliseconds)
            {
                var remaining = Math.Clamp(1.0 - (double)clock.ElapsedMilliseconds / FadeOutMilliseconds, 0.0, 1.0);
                lock (_lock)
                {
                    if (!FadeStillValidLocked(device, deviceGeneration, fadeGeneration))
                        return;
                    try { device.Volume = (float)(startVolume * remaining); }
                    catch { return; }
                }
                Thread.Sleep(8);
            }

            string? error = null;
            var changed = false;
            lock (_lock)
            {
                if (!FadeStillValidLocked(device, deviceGeneration, fadeGeneration))
                    return;
                _fadeActive = false;
                unchecked { _fadeGeneration++; }
                try
                {
                    if (stop)
                    {
                        device.Stop();
                        _prefetch?.Seek(TimeSpan.Zero);
                    }
                    else
                    {
                        device.Pause();
                    }
                    ApplyVolumeLocked();
                    changed = true;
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

        private bool FadeStillValidLocked(WaveOut device, int deviceGeneration, int fadeGeneration)
            => !_disposed && _fadeActive && fadeGeneration == _fadeGeneration
               && deviceGeneration == _deviceGeneration && ReferenceEquals(_outputDevice, device);

        private void CancelFadeLocked(bool restoreVolume)
        {
            if (!_fadeActive && _fadeGeneration == 0) return;
            unchecked { _fadeGeneration++; }
            _fadeActive = false;
            if (restoreVolume)
                ApplyVolumeLocked();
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
            CancelFadeLocked(restoreVolume: false);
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
            _limiter = null;
            if (_prefetch != null)
            {
                try { _prefetch.Dispose(); } catch { }
                _prefetch = null;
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
                _disposed = true;
                unchecked { _deviceGeneration++; }
                DisposeCurrentLocked();
            }
        }
    }
}
