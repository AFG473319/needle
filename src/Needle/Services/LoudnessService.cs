using System;
using System.Collections.Generic;
using System.Threading;
using NAudio.Wave;

namespace Needle.Services
{
    /// <summary>One track's loudness, measured by decoding the audio: gated RMS and true peak, both dBFS.</summary>
    public readonly struct LoudnessMeasurement
    {
        public LoudnessMeasurement(double rmsDb, double peakDb)
        {
            RmsDb = rmsDb;
            PeakDb = peakDb;
        }

        public double RmsDb { get; }
        public double PeakDb { get; }
    }

    /// <summary>
    /// Local loudness measurement and gain math for volume normalization. Everything is
    /// computed from the decoded samples on this computer; audio files are never modified.
    /// The RMS figure uses the same two-stage gating idea as BS.1770 (absolute gate, then a
    /// relative gate 10 dB below the ungated level) over 400 ms blocks, which keeps quiet
    /// intros and silence from dragging a loud song's average down. Channel powers are
    /// summed, so a mono and a stereo song at the same level per channel measure the same
    /// difference as they sound.
    /// </summary>
    public static class LoudnessService
    {
        /// <summary>Average loudness every song is matched to, in gated RMS dBFS summed
        /// over channels (about -15 LUFS for stereo music).</summary>
        public const double AverageTargetDb = -15.0;
        /// <summary>Boosts that would raise peaks above this level are limited in playback, in dBFS.</summary>
        public const double PeakCeilingDb = -1.0;
        public const double MinGainDb = -18.0;
        public const double MaxGainDb = 18.0;

        private const double AbsoluteGateDb = -60.0;
        private const double RelativeGateDb = 10.0;

        public static double DbToLinear(double db) => Math.Pow(10.0, db / 20.0);

        public static double LinearToDb(double linear)
            => linear > 0 && double.IsFinite(linear) ? 20.0 * Math.Log10(linear) : double.NegativeInfinity;

        /// <summary>Gated RMS loudness (dBFS) from per-block mean squares; null when nothing is audible.</summary>
        public static double? ComputeRmsDb(IReadOnlyList<double> blockMeanSquares)
        {
            if (blockMeanSquares == null || blockMeanSquares.Count == 0)
                return null;

            var absoluteGate = Math.Pow(10.0, AbsoluteGateDb / 10.0);
            var sum = 0.0;
            var count = 0;
            foreach (var meanSquare in blockMeanSquares)
            {
                if (double.IsFinite(meanSquare) && meanSquare > absoluteGate)
                {
                    sum += meanSquare;
                    count++;
                }
            }
            if (count == 0)
                return null;

            var ungated = sum / count;
            var relativeGate = ungated * Math.Pow(10.0, -RelativeGateDb / 10.0);
            var gatedSum = 0.0;
            var gatedCount = 0;
            foreach (var meanSquare in blockMeanSquares)
            {
                if (double.IsFinite(meanSquare) && meanSquare > absoluteGate && meanSquare > relativeGate)
                {
                    gatedSum += meanSquare;
                    gatedCount++;
                }
            }
            if (gatedCount == 0)
                return null;

            return 10.0 * Math.Log10(gatedSum / gatedCount);
        }

        /// <summary>Gain (dB) for one measured track: average mode matches the target
        /// loudness, peak mode matches the peak ceiling. Boosts are not held back by the
        /// song's own peak; the playback limiter keeps the boosted peaks under the ceiling.
        /// The gain is capped to <see cref="MinGainDb"/>..<see cref="MaxGainDb"/>.</summary>
        public static double ComputeGainDb(LoudnessMeasurement measurement, Models.LoudnessMode mode)
        {
            var gain = mode == Models.LoudnessMode.Peak
                ? PeakCeilingDb - measurement.PeakDb
                : AverageTargetDb - measurement.RmsDb;
            if (!double.IsFinite(gain))
                return 0.0;
            return Math.Clamp(gain, MinGainDb, MaxGainDb);
        }

        /// <summary>Linear playback gain for a track, or 1.0 when normalization is off or unmeasured.</summary>
        public static double GainLinearFor(double? rmsDb, double? peakDb, bool enabled, Models.LoudnessMode mode)
        {
            if (!enabled || rmsDb == null || peakDb == null
                || !double.IsFinite(rmsDb.Value) || !double.IsFinite(peakDb.Value))
                return 1.0;
            return DbToLinear(ComputeGainDb(new LoudnessMeasurement(rmsDb.Value, peakDb.Value), mode));
        }

        /// <summary>Decodes a track and measures it. Returns null for silent, corrupt or
        /// unsupported files instead of throwing, so one bad file cannot stop a library pass.</summary>
        public static LoudnessMeasurement? Measure(string filePath, CancellationToken cancellationToken = default)
        {
            WaveStream? reader = null;
            try
            {
                reader = AudioPlayerService.CreateReader(filePath);
                var provider = reader.ToSampleProvider();
                var format = provider.WaveFormat;
                var channels = Math.Max(1, format.Channels);
                var blockFrames = Math.Max(1, (int)Math.Round(format.SampleRate * 0.4));

                var blockMeanSquares = new List<double>();
                var buffer = new float[8192];
                var blockSumSquares = 0.0;
                var blockFramesSeen = 0;
                var peak = 0.0;

                int read;
                while ((read = provider.Read(buffer.AsSpan())) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (var i = 0; i + channels <= read; i += channels)
                    {
                        var frameSum = 0.0;
                        for (var c = 0; c < channels; c++)
                        {
                            var sample = buffer[i + c];
                            if (!double.IsFinite(sample))
                                continue;
                            var abs = Math.Abs((double)sample);
                            if (abs > peak)
                                peak = abs;
                            frameSum += (double)sample * sample;
                        }
                        blockSumSquares += frameSum;
                        blockFramesSeen++;
                        if (blockFramesSeen >= blockFrames)
                        {
                            blockMeanSquares.Add(blockSumSquares / blockFramesSeen);
                            blockSumSquares = 0.0;
                            blockFramesSeen = 0;
                        }
                    }
                }
                if (blockFramesSeen > 0)
                    blockMeanSquares.Add(blockSumSquares / blockFramesSeen);
                reader.Dispose();
                reader = null;

                if (peak <= 0)
                    return null;
                var rmsDb = ComputeRmsDb(blockMeanSquares);
                if (rmsDb == null || !double.IsFinite(rmsDb.Value))
                    return null;
                return new LoudnessMeasurement(rmsDb.Value, LinearToDb(peak));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { reader?.Dispose(); } catch { }
            }
        }
    }
}
