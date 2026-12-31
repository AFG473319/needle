using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using NAudio.Wave;

namespace Needle.Services
{
    /// <summary>
    /// Decodes a track ahead of playback into a small in-memory buffer on its own
    /// above-normal-priority thread, so the audio device thread only copies samples and
    /// never waits for disk reads or decoding when the computer is busy. If the buffer
    /// runs dry, Read feeds silence so the audio device keeps running.
    /// </summary>
    internal sealed class PrefetchingSampleProvider : ISampleProvider, IDisposable
    {
        private const double BufferSeconds = 8.0;
        private const double ChunkSeconds = 0.1;

        private sealed class Chunk
        {
            public float[] Samples = Array.Empty<float>();
            public int Count;
            public int Offset;
        }

        private readonly WaveStream _reader;
        private readonly ISampleProvider _source;
        private readonly WaveFormat _waveFormat;
        private readonly int _channels;
        private readonly int _sampleRate;
        private readonly int _targetSamples;
        private readonly int _chunkSamples;
        private readonly object _bufferLock = new object();
        private readonly Queue<Chunk> _chunks = new Queue<Chunk>();
        private readonly Thread _thread;

        // Guarded by _bufferLock.
        private int _bufferedSamples;
        private bool _eof;
        private bool _disposed;
        private int _generation;
        private long? _pendingSeekFrames;
        private long _baseFrames;
        private long _deliveredSamples;

        public PrefetchingSampleProvider(WaveStream reader, double initialPositionSeconds = 0)
        {
            _reader = reader;
            _source = reader.ToSampleProvider();
            _waveFormat = _source.WaveFormat;
            _channels = Math.Max(1, _waveFormat.Channels);
            _sampleRate = Math.Max(1, _waveFormat.SampleRate);
            _chunkSamples = Math.Max(_channels, (int)Math.Round(_sampleRate * ChunkSeconds) * _channels);
            _targetSamples = Math.Max(_chunkSamples * 2, (int)Math.Round(_sampleRate * BufferSeconds) * _channels);

            if (double.IsFinite(initialPositionSeconds) && initialPositionSeconds > 0)
            {
                var frames = (long)Math.Round(initialPositionSeconds * _sampleRate);
                _pendingSeekFrames = frames;
                _baseFrames = frames;
            }

            _thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "NeedleAudioPrefetch",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();

            // Wait for the first decoded block so playback starts at the right position.
            lock (_bufferLock)
            {
                var deadline = Environment.TickCount64 + 500;
                while (!_disposed && !_eof && _bufferedSamples == 0)
                {
                    var remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0)
                        break;
                    Monitor.Wait(_bufferLock, (int)remaining);
                }
            }
        }

        public WaveFormat WaveFormat => _waveFormat;

        /// <summary>Position of the audio handed to the device so far, in seconds.</summary>
        public double PositionSeconds
        {
            get
            {
                lock (_bufferLock)
                {
                    return (_baseFrames + _deliveredSamples / _channels) / (double)_sampleRate;
                }
            }
        }

        public int Read(float[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            var written = 0;
            var count = buffer.Length;
            lock (_bufferLock)
            {
                while (written < count)
                {
                    if (_chunks.Count == 0)
                    {
                        if (_eof)
                            break;
                        // The decoder fell behind (heavy load or a slow disk): feed silence
                        // and keep the device running instead of blocking the audio thread.
                        buffer.Slice(written).Clear();
                        written = count;
                        break;
                    }

                    var chunk = _chunks.Peek();
                    var take = Math.Min(chunk.Count - chunk.Offset, count - written);
                    chunk.Samples.AsSpan(chunk.Offset, take).CopyTo(buffer.Slice(written, take));
                    chunk.Offset += take;
                    written += take;
                    _bufferedSamples -= take;
                    _deliveredSamples += take;
                    if (chunk.Offset >= chunk.Count)
                    {
                        _chunks.Dequeue();
                        ArrayPool<float>.Shared.Return(chunk.Samples);
                    }
                }

                if (_bufferedSamples < _targetSamples)
                    Monitor.PulseAll(_bufferLock);
            }
            return written;
        }

        /// <summary>Jumps to a new position: drops the buffered audio and lets the decoder
        /// thread seek before it reads again. Never blocks the caller on the reader.</summary>
        public void Seek(TimeSpan position)
        {
            var seconds = double.IsFinite(position.TotalSeconds) && position.TotalSeconds > 0
                ? position.TotalSeconds
                : 0;
            var frames = (long)Math.Round(seconds * _sampleRate);
            lock (_bufferLock)
            {
                if (_disposed)
                    return;
                ReturnBufferedChunksLocked();
                _bufferedSamples = 0;
                _eof = false;
                _deliveredSamples = 0;
                _baseFrames = frames;
                _pendingSeekFrames = frames;
                unchecked { _generation++; }
                Monitor.PulseAll(_bufferLock);
            }
        }

        private void WorkerLoop()
        {
            var scratch = new float[_chunkSamples];
            while (true)
            {
                long? seekFrames = null;
                lock (_bufferLock)
                {
                    while (!_disposed && _pendingSeekFrames == null
                           && (_eof || _bufferedSamples >= _targetSamples))
                        Monitor.Wait(_bufferLock);
                    if (_disposed)
                        return;
                    if (_pendingSeekFrames is long pending)
                    {
                        _pendingSeekFrames = null;
                        seekFrames = pending;
                    }
                }

                if (seekFrames is long target)
                {
                    try
                    {
                        _reader.CurrentTime = TimeSpan.FromSeconds((double)target / _sampleRate);
                    }
                    catch
                    {
                        // A corrupt or VBR file can refuse the seek; keep reading where it is.
                    }
                    continue;
                }

                int generation;
                lock (_bufferLock)
                {
                    if (_disposed)
                        return;
                    if (_eof)
                        continue;
                    generation = _generation;
                }

                int read;
                try
                {
                    read = _source.Read(scratch.AsSpan(0, _chunkSamples));
                }
                catch
                {
                    // Decoder failure mid-track: end the track cleanly instead of crashing.
                    read = 0;
                }

                lock (_bufferLock)
                {
                    if (_disposed)
                        return;
                    if (generation != _generation || _pendingSeekFrames != null)
                        continue;
                    if (read <= 0)
                    {
                        _eof = true;
                        Monitor.PulseAll(_bufferLock);
                        continue;
                    }

                    var samples = ArrayPool<float>.Shared.Rent(read);
                    Array.Copy(scratch, samples, read);
                    _chunks.Enqueue(new Chunk { Samples = samples, Count = read });
                    _bufferedSamples += read;
                    Monitor.PulseAll(_bufferLock);
                }
            }
        }

        private void ReturnBufferedChunksLocked()
        {
            while (_chunks.Count > 0)
            {
                var chunk = _chunks.Dequeue();
                if (chunk.Samples.Length > 0)
                    ArrayPool<float>.Shared.Return(chunk.Samples);
            }
        }

        public void Dispose()
        {
            lock (_bufferLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                ReturnBufferedChunksLocked();
                Monitor.PulseAll(_bufferLock);
            }
        }
    }
}
