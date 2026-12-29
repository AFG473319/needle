using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Needle.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// Drives one modeless <see cref="Views.ApplyProgressWindow"/> from a background pass.
        /// Reports are marshalled to the UI thread without waiting, so file I/O never stalls on
        /// a busy dispatcher and the window always paints smoothly.
        /// </summary>
        private sealed class ApplyProgress : IDisposable
        {
            private readonly Views.ApplyProgressWindow _window;
            private readonly CancellationTokenSource _stop = new();
            private readonly Dispatcher _dispatcher;
            private long _lastReportTick;

            public CancellationToken Token => _stop.Token;
            public bool IsCancellationRequested => _stop.IsCancellationRequested;

            public ApplyProgress(string heading, string intro, int total)
            {
                _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
                _window = new Views.ApplyProgressWindow(heading, intro, total);
                if (Application.Current?.MainWindow is Window owner)
                    _window.Owner = owner;
                _window.StopRequested += (_, _) => Cancel();
                try { _window.Show(); } catch { }
            }

            public void Cancel()
            {
                try { _stop.Cancel(); } catch (ObjectDisposedException) { }
            }

            public void Report(int done, int total, string? current = null, string? details = null, string? phase = null)
            {
                if (_dispatcher.HasShutdownStarted) return;
                // Keep the UI dispatcher light on large libraries; always deliver the final state.
                var now = Environment.TickCount64;
                if (done < total && now - Interlocked.Read(ref _lastReportTick) < 40)
                    return;
                Interlocked.Exchange(ref _lastReportTick, now);
                _ = _dispatcher.BeginInvoke(new Action(() =>
                {
                    try { _window.SetProgress(done, total, current, details, phase); } catch { }
                }), DispatcherPriority.Background);
            }

            public void Finish(string summary, bool stopped = false)
            {
                if (_dispatcher.HasShutdownStarted) return;
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    try { _window.Finish(summary, stopped); } catch { }
                }), DispatcherPriority.Normal);
            }

            public void Dispose()
            {
                Cancel();
                if (!_dispatcher.HasShutdownStarted)
                {
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { if (!_window.IsFinished) _window.Close(); } catch { }
                    }), DispatcherPriority.Background);
                }
                try { _stop.Dispose(); } catch { }
            }
        }

        /// <summary>Lets the progress window paint its last state before a UI-thread library refresh.</summary>
        private static async Task YieldForProgressAsync()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                await Task.Yield();
                return;
            }
            var painted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = dispatcher.BeginInvoke(new Action(() => painted.TrySetResult(true)), DispatcherPriority.Render);
            await painted.Task;
        }
    }
}
