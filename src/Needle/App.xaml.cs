using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Needle
{
    public partial class App : Application
    {
        internal static System.Diagnostics.Stopwatch StartupWatch = System.Diagnostics.Stopwatch.StartNew();
        internal static void Trace(string what)
        {
            var path = Environment.GetEnvironmentVariable("NEEDLE_TRACE");
            if (!string.IsNullOrEmpty(path))
                try { File.AppendAllText(path, $"{StartupWatch.ElapsedMilliseconds}ms {what}\n"); } catch { }
        }
        private static BitmapImage? _appMark;

        /// <summary>The app icon decoded once from the embedded PNG, shared by in-app branding.</summary>
        public static BitmapImage? AppMark
        {
            get
            {
                if (_appMark != null) return _appMark;
                try
                {
                    var info = GetResourceStream(new Uri("pack://application:,,,/Needle;component/NeedleMark.png"));
                    if (info?.Stream == null) return null;
                    using var stream = info.Stream;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    _appMark = image;
                }
                catch { }
                return _appMark;
            }
        }

        private static Mutex? _singleInstanceMutex;
        private static readonly object CrashLogLock = new object();
        private static string? _harnessDataDirectory;
        private static readonly string SingleInstanceName = @"Local\Needle.SingleInstance";
        private static readonly string HarnessInstanceName = @"Local\Needle.SingleInstance.Harness";
        private bool _startupComplete;
        private static bool _harnessMode;

        public App()
        {
            StartupWatch.Restart();
            Trace("App ctor");
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Trace("OnStartup");

            var args = e.Args;
            var harness = args.Contains("--harness", StringComparer.OrdinalIgnoreCase);
            _harnessMode = harness;
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
                    _harnessDataDirectory = args[i + 1];
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, unhandled) => LogCrash(unhandled.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, faulted) =>
            {
                LogCrash(faulted.Exception);
                faulted.SetObserved();
            };

            var mutexName = harness ? HarnessInstanceName : SingleInstanceName;
            try
            {
                _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
                if (!createdNew)
                {
                    if (!harness)
                        MessageBox.Show("Needle is already running.", "Needle", MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown();
                    return;
                }
            }
            catch (AbandonedMutexException)
            {
                // A previous instance exited without releasing the mutex; take ownership and continue.
                try { _singleInstanceMutex = new Mutex(true, mutexName, out _); } catch { }
            }
            catch { }

            try
            {
                Trace("before MainWindow");
                var window = new Views.MainWindow(harness, _harnessDataDirectory);
                Trace("after MainWindow");
                MainWindow = window;
                // Windows can end the session without raising Window.Closing.
                SessionEnding += (_, _) => window.FlushBeforeExit();

                // --minimized opens straight in the tray, for starting with Windows. Creating
                // the HWND without showing it still fires SourceInitialized, so media keys and
                // system transport controls are registered from the first launch.
                if (harness)
                {
                    // Off-screen, inactive and absent from the taskbar: the HWND exists so WPF
                    // layout and RenderTargetBitmap work, but nothing can appear on the desktop.
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -32000;
                    window.Top = -32000;
                    window.Show();
                    window.StartHarness();
                }
                else if (!args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
                    window.Show();
                else
                    new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                Trace("after show");
                _startupComplete = true;
            }
            catch (Exception ex)
            {
                LogCrash(ex);
                if (!harness)
                {
                    try
                    {
                        MessageBox.Show(
                            "Needle could not start.\n\nDetails were written to the crash log in your local app data folder.",
                            "Needle", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    catch { }
                }
                Shutdown(-1);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogCrash(e.Exception);
            e.Handled = true;
            if (!_startupComplete)
                try { Shutdown(-1); } catch { }
        }

        private static void LogCrash(Exception? ex)
        {
            if (ex == null)
                return;
            lock (CrashLogLock)
            {
                try
                {
                    var dir = !string.IsNullOrWhiteSpace(_harnessDataDirectory) && _harnessMode
                        ? _harnessDataDirectory
                        : Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "Needle", "logs");
                    Directory.CreateDirectory(dir);
                    var path = Path.Combine(dir, "crash.log");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 1024 * 1024)
                        File.Move(path, path + ".old", overwrite: true);
                    File.AppendAllText(path, $"[{DateTime.Now:O}] {ex}\n\n");
                }
                catch { }
            }
        }
    }

    // Windows "Show animations in windows" applies to built-in controls only; custom
    // storyboards read these durations through StaticResource when the theme loads.
    internal static class MotionDurations
    {
        private static Duration For(double seconds)
            => SystemParameters.ClientAreaAnimation
                ? new Duration(TimeSpan.FromSeconds(seconds))
                : new Duration(TimeSpan.Zero);

        public static Duration PageFade => For(0.24);
        public static Duration PageRise => For(0.32);
        public static Duration DialogFade => For(0.18);
        public static Duration DialogRise => For(0.24);
        public static Duration MenuFade => For(0.1);
        public static Duration MenuRise => For(0.16);
    }
}
