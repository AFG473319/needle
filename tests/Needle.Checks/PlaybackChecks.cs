using System;
using System.IO;
using System.Threading;
using NAudio.Wave;
using Needle.Services;

namespace Needle.Checks
{
    internal static partial class Program
    {
        private static void AudioPrefetchChecks(string tempRoot)
        {
            var wavPath = Path.Combine(tempRoot, "prefetch-tone.wav");
            WriteToneWav(wavPath, amplitude: 0.5);

            using var reader = new AudioFileReader(wavPath);
            using var prefetch = new PrefetchingSampleProvider(reader);
            var format = prefetch.WaveFormat;
            var block = new float[format.Channels * 400]; // 50 ms blocks

            // 1 second tone at 8 kHz: reading half the file advances the position by about 0.5 s.
            var readTotal = 0;
            var target = format.SampleRate / 2 * format.Channels;
            while (readTotal < target)
            {
                var read = prefetch.Read(block, 0, Math.Min(block.Length, target - readTotal));
                if (read <= 0)
                    break;
                readTotal += read;
            }
            Check(readTotal == target, "prefetch delivers decoded samples");
            Check(Math.Abs(prefetch.PositionSeconds - 0.5) < 0.06, "prefetch position follows delivered samples");

            // Seeking starts over from the target position even with buffered audio queued.
            prefetch.Seek(TimeSpan.Zero);
            Check(prefetch.PositionSeconds < 0.01, "seek resets the reported position");
            SpinWait.SpinUntil(() => prefetch.Read(block, 0, block.Length) > 0, 1000);

            // Play to the end: the provider reports end of stream instead of looping.
            var guard = 0;
            while (prefetch.Read(block, 0, block.Length) > 0 && guard++ < 1500)
                Thread.Sleep(1);
            Check(guard < 1500, "prefetch reaches end of stream");

            // Seeking back after the end makes the track readable again.
            prefetch.Seek(TimeSpan.Zero);
            var afterSeek = 0;
            SpinWait.SpinUntil(() =>
            {
                afterSeek = prefetch.Read(block, 0, block.Length);
                return afterSeek > 0;
            }, 1000);
            Check(afterSeek > 0 && prefetch.PositionSeconds < 0.1, "seek after end of stream resumes decoding");
        }

        private sealed class ConstantSampleProvider : ISampleProvider
        {
            private readonly float _value;
            private int _remainingFrames;

            public ConstantSampleProvider(float value, int frames)
            {
                _value = value;
                _remainingFrames = frames;
            }

            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(8000, 1);

            public int Read(Span<float> buffer)
            {
                var count = Math.Min(buffer.Length, _remainingFrames);
                buffer.Slice(0, count).Fill(_value);
                _remainingFrames -= count;
                return count;
            }
        }

        private static void LimiterChecks()
        {
            var ceiling = (float)Math.Pow(10.0, LoudnessService.PeakCeilingDb / 20.0);
            var limiter = new PeakLimiterSampleProvider(new ConstantSampleProvider(0.95f, 400), LoudnessService.PeakCeilingDb);
            var block = new float[400];
            var read = limiter.Read(block.AsSpan());
            var max = 0f;
            for (var i = 0; i < read; i++)
                max = Math.Max(max, Math.Abs(block[i]));
            Check(read == 400 && max <= ceiling + 1e-4f && max > ceiling * 0.9f,
                "limiter holds boosted peaks at the ceiling");

            var quietLimiter = new PeakLimiterSampleProvider(new ConstantSampleProvider(0.5f, 100), LoudnessService.PeakCeilingDb);
            var quiet = new float[100];
            var quietRead = quietLimiter.Read(quiet.AsSpan());
            var untouched = quietRead == 100;
            for (var i = 0; i < quietRead && untouched; i++)
                untouched = Math.Abs(quiet[i] - 0.5f) < 1e-6f;
            Check(untouched, "limiter leaves samples under the ceiling untouched");
        }

        private static void BackgroundPriorityChecks()
        {
            var before = Thread.CurrentThread.Priority;
            var inside = before;
            using (BackgroundPriority.Lower())
                inside = Thread.CurrentThread.Priority;
            Check(inside == ThreadPriority.BelowNormal, "background work runs below normal priority");
            Check(Thread.CurrentThread.Priority == before, "thread priority is restored after background work");
        }
    }
}
