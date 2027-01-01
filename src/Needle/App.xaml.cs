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
        private static FileStream? _instanceLock;
        private static readonly object CrashLogLock = new object();
        private static string? _harnessDataDirectory;
        // Global\ covers fast user switching and RDP sessions, where Local\ would let a
        // second instance open the same database.
        private static readonly string SingleInstanceName = @"Global\Needle.SingleInstance";
        private static readonly string HarnessInstanceName = @"Global\Needle.SingleInstance.Harness";
        private bool _startupComplete;
        private static bool _harnessMode;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var args = e.Args;
            var harness = args.Contains("--harness", StringComparer.OrdinalIgnoreCase);
            _harnessMode = harness;
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
                    _harnessDataDirectory = args[i + 1];
            }
            // Harness runs never share the real library unless --data-dir points at one.
            if (harness && string.IsNullOrWhiteSpace(_harnessDataDirectory))
                _harnessDataDirectory = Path.Combine(Path.GetTempPath(), "NeedleHarness", Environment.ProcessId.ToString());

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, unhandled) => LogCrash(unhandled.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, faulted) =>
            {
                LogCrash(faulted.Exception);
                faulted.SetObserved();
            };

            var mutexName = harness ? HarnessInstanceName : SingleInstanceName;
            if (!AcquireInstanceMutex(mutexName, harness))
                return;

            var dataDirectory = !string.IsNullOrWhiteSpace(_harnessDataDirectory) && harness
                ? _harnessDataDirectory!
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Needle");
            if (!AcquireDataDirectoryLock(dataDirectory))
            {
                if (!harness)
                    MessageBox.Show("Needle is already using this library.", "Needle", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            try
            {
                var window = new Views.MainWindow(harness, _harnessDataDirectory);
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

        private bool AcquireInstanceMutex(string mutexName, bool harness)
        {
            try
            {
                _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
                if (createdNew)
                    return true;
            }
            catch (AbandonedMutexException)
            {
                // A previous instance exited without releasing the mutex; take ownership and continue.
                try
                {
                    _singleInstanceMutex = new Mutex(true, mutexName, out _);
                    return true;
                }
                catch { }
            }
            catch
            {
                // The global namespace can be unavailable in restricted sessions; fall back to
                // a session-local mutex rather than running without single-instance protection.
                try
                {
                    var localName = mutexName.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase)
                        ? @"Local\" + mutexName.Substring("Global\\".Length)
                        : mutexName;
                    _singleInstanceMutex = new Mutex(true, localName, out var localCreated);
                    if (localCreated)
                        return true;
                }
                catch { }
            }

            if (!harness)
                MessageBox.Show("Needle is already running.", "Needle", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return false;
        }

        /// <summary>Holds an exclusive lock beside the database so two processes can never
        /// open the same library at once (for example a harness run pointed at real data).</summary>
        private static bool AcquireDataDirectoryLock(string dataDirectory)
        {
            try
            {
                Directory.CreateDirectory(dataDirectory);
                var lockPath = Path.Combine(dataDirectory, "needle.instance.lock");
                _instanceLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch
            {
                return false;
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
