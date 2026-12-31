using System;
using NAudio.Wave;

namespace Needle.Services
{
    /// <summary>Keeps sample peaks at or below a ceiling after the loudness gain, so a quiet
    /// song can be raised to the target level without clipping. Samples under the ceiling
    /// pass through unchanged; a gain cut recovers smoothly over a short release time.</summary>
    internal sealed class PeakLimiterSampleProvider : ISampleProvider
    {
        private const double ReleaseSeconds = 0.15;

        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly float _releasePerFrame;
        private volatile float _ceiling;
        private float _gain = 1f;

        public PeakLimiterSampleProvider(ISampleProvider source, double ceilingDb)
        {
            _source = source;
            var format = source.WaveFormat;
            _channels = Math.Max(1, format.Channels);
            var sampleRate = Math.Max(1, format.SampleRate);
            _releasePerFrame = (float)(1.0 - Math.Exp(-1.0 / (sampleRate * ReleaseSeconds)));
            CeilingDb = ceilingDb;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        /// <summary>Ceiling in dBFS. At 0 dBFS the limiter only guards against full-scale overs.</summary>
        public double CeilingDb
        {
            get => 20.0 * Math.Log10(_ceiling > 0 ? _ceiling : 1.0);
            set => _ceiling = (float)Math.Pow(10.0, (double.IsFinite(value) ? value : 0.0) / 20.0);
        }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            var read = _source.Read(buffer);
            var channels = _channels;
            var frames = read / channels;
            if (frames <= 0)
                return read;

            var ceiling = _ceiling;
            var gain = _gain;
            for (var f = 0; f < frames; f++)
            {
                var start = f * channels;
                var peak = 0f;
                for (var c = 0; c < channels; c++)
                {
                    var abs = Math.Abs(buffer[start + c]);
                    if (abs > peak)
                        peak = abs;
                }

                if (peak > 0f && peak * gain > ceiling)
                {
                    // Instant attack: turn this frame down to the ceiling.
                    gain = ceiling / peak;
                }
                else if (gain < 1f)
                {
                    gain += (1f - gain) * _releasePerFrame;
                    if (gain > 1f)
                        gain = 1f;
                }

                if (gain < 1f)
                {
                    for (var c = 0; c < channels; c++)
                        buffer[start + c] *= gain;
                }
            }
            _gain = gain;
            return read;
        }
    }
}
