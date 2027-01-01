using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    /// <summary>Volume normalization: keeps songs from different sources at a consistent
    /// level by measuring each file locally and applying a per-track gain.</summary>
    public sealed partial class MainViewModel
    {
        private CancellationTokenSource? _loudnessStop;
        private bool _isAnalyzingLoudness;
        private string _loudnessAnalysisText = string.Empty;

        public bool NormalizeVolume
        {
            get => _settings.NormalizeVolume;
            set
            {
                if (_settings.NormalizeVolume == value) return;
                _settings.NormalizeVolume = value;
                SaveSettingsSafe();
                OnPropertyChanged();
                ApplyNormalizationForCurrentTrack();
                // Turning it on without measurements would restore order only song by song;
                // measure whatever is missing right away, in the background.
                if (value)
                    _ = AnalyzeLoudnessAsync();
            }
        }

        /// <summary>0 = match average loudness, 1 = match peaks. Bound to a ComboBox index.</summary>
        public int NormalizeModeIndex
        {
            get => (int)_settings.NormalizeMode;
            set
            {
                var mode = value == 1 ? LoudnessMode.Peak : LoudnessMode.Average;
                if (_settings.NormalizeMode == mode) return;
                _settings.NormalizeMode = mode;
                SaveSettingsSafe();
                OnPropertyChanged();
                ApplyNormalizationForCurrentTrack();
            }
        }

        public bool IsAnalyzingLoudness
        {
            get => _isAnalyzingLoudness;
            private set
            {
                if (SetProperty(ref _isAnalyzingLoudness, value))
                    AnalyzeLoudnessCommand?.RaiseCanExecuteChanged();
            }
        }

        public string LoudnessAnalysisText
        {
            get => _loudnessAnalysisText;
            private set => SetProperty(ref _loudnessAnalysisText, value);
        }

        internal void ApplyNormalizationForTrack(Track? track)
        {
            _player.NormalizationGain = LoudnessService.GainLinearFor(
                track?.LoudnessRmsDb, track?.LoudnessPeakDb, _settings.NormalizeVolume, _settings.NormalizeMode);
        }

        internal void ApplyNormalizationForCurrentTrack() => ApplyNormalizationForTrack(CurrentTrack);

        /// <summary>Measures every song that has no loudness yet (or the given ones). Local
        /// decoding only; each file is opened read-only and never written.</summary>
        private async Task AnalyzeLoudnessAsync(IReadOnlyList<Track>? only = null)
        {
            if (IsAnalyzingLoudness || _disposed)
                return;

            var targets = (only ?? _allTracks.Where(t => t.LoudnessRmsDb == null).ToList()).ToList();
            if (targets.Count == 0)
            {
                LoudnessAnalysisText = "Every song in the library already has a loudness measurement.";
                return;
            }

            _loudnessStop?.Dispose();
            var stop = new CancellationTokenSource();
            _loudnessStop = stop;
            var token = stop.Token;
            IsAnalyzingLoudness = true;

            var analyzed = 0;
            var failed = 0;
            var done = 0;
            try
            {
                foreach (var track in targets)
                {
                    if (token.IsCancellationRequested)
                        break;

                    LoudnessMeasurement? result = null;
                    try
                    {
                        result = await Task.Run(() => BackgroundPriority.Run(() => LoudnessService.Measure(track.FilePath, token)), token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        result = null;
                    }

                    if (result != null)
                    {
                        track.LoudnessRmsDb = result.Value.RmsDb;
                        track.LoudnessPeakDb = result.Value.PeakDb;
                        try { _db.SaveLoudness(track.FilePath, result.Value.RmsDb, result.Value.PeakDb); }
                        catch (Exception ex) { ReportPersistenceError("loudness measurements", ex); }
                        analyzed++;
                    }
                    else
                    {
                        failed++;
                    }

                    done++;
                    LoudnessAnalysisText = $"Analyzing loudness… {done} of {targets.Count}";
                }
            }
            finally
            {
                IsAnalyzingLoudness = false;
                if (ReferenceEquals(_loudnessStop, stop))
                {
                    _loudnessStop = null;
                    stop.Dispose();
                }
            }

            ApplyNormalizationForCurrentTrack();
            var summary = token.IsCancellationRequested
                ? $"Loudness analysis stopped — {analyzed} song{(analyzed == 1 ? "" : "s")} measured."
                : $"Loudness measured for {analyzed} song{(analyzed == 1 ? "" : "s")}"
                  + (failed > 0 ? $"; {failed} could not be read" : "") + ".";
            LoudnessAnalysisText = summary;
            StatusMessage = summary;
        }
    }
}
