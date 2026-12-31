using System;
using System.Threading;

namespace Needle.Services
{
    /// <summary>Runs heavy background work (library scans, loudness measurement, artwork
    /// decoding) at below-normal thread priority, so audio playback and the window keep
    /// their share of CPU when the computer is under load.</summary>
    public static class BackgroundPriority
    {
        /// <summary>Lowers the current thread's priority until the returned scope is disposed.</summary>
        public static IDisposable Lower() => new Scope();

        public static void Run(Action action)
        {
            using (Lower())
                action();
        }

        public static T Run<T>(Func<T> func)
        {
            using (Lower())
                return func();
        }

        private sealed class Scope : IDisposable
        {
            private readonly ThreadPriority _previous;
            private bool _disposed;

            public Scope()
            {
                var thread = Thread.CurrentThread;
                _previous = thread.Priority;
                if (_previous != ThreadPriority.BelowNormal)
                {
                    try { thread.Priority = ThreadPriority.BelowNormal; }
                    catch { _previous = ThreadPriority.BelowNormal; }
                }
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                try
                {
                    var thread = Thread.CurrentThread;
                    if (thread.Priority != _previous)
                        thread.Priority = _previous;
                }
                catch
                {
                    // Priority could not be restored; the thread keeps running normally otherwise.
                }
            }
        }
    }
}
