using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Needle
{
    public partial class App : Application
    {
        private static Mutex? _singleInstanceMutex;
        private static readonly object CrashLogLock = new object();
        private bool _startupComplete;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LogCrash(args.Exception);
                args.SetObserved();
            };

            try
            {
                _singleInstanceMutex = new Mutex(true, @"Local\Needle.SingleInstance", out var createdNew);
                if (!createdNew)
                {
                    MessageBox.Show("Needle is already running.", "Needle", MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown();
                    return;
                }
            }
            catch (AbandonedMutexException)
            {
                // A previous instance exited without releasing the mutex; take ownership and continue.
                try { _singleInstanceMutex = new Mutex(true, @"Local\Needle.SingleInstance", out _); } catch { }
            }
            catch { }

            try
            {
                var window = new Views.MainWindow();
                MainWindow = window;
                // Windows can end the session without raising Window.Closing.
                SessionEnding += (_, _) => window.FlushBeforeExit();

                // --minimized opens straight in the tray, for starting with Windows. Creating
                // the HWND without showing it still fires SourceInitialized, so media keys and
                // system transport controls are registered from the first launch.
                if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
                    window.Show();
                else
                    new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                _startupComplete = true;
            }
            catch (Exception ex)
            {
                LogCrash(ex);
                try
                {
                    MessageBox.Show(
                        "Needle could not start. Your library database may be damaged.\n\nDetails were written to the crash log in your local app data folder.",
                        "Needle", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { }
                Shutdown(-1);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogCrash(e.Exception);
            e.Handled = true;
            if (!_startupComplete)
            {
                try { Shutdown(-1); } catch { }
            }
        }

        private static void LogCrash(Exception? ex)
        {
            if (ex == null)
                return;
            lock (CrashLogLock)
            {
                try
                {
                    var dir = Path.Combine(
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
}
