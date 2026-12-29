using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Needle.Views
{
    /// <summary>
    /// Modeless progress for bulk apply passes (writing tags and covers to files, applying online
    /// matches). Playback and browsing stay usable; Stop cancels cooperatively between files, so
    /// work already completed stays and the rest is left untouched.
    /// </summary>
    public partial class ApplyProgressWindow : Window
    {
        private const double CloseDelaySeconds = 2.2;

        private DispatcherTimer? _closeTimer;
        private bool _finished;
        private int _done;
        private int _total;

        /// <summary>Raised when the user presses Stop, clicks the title bar Close, or closes the window.</summary>
        public event EventHandler? StopRequested;

        public bool WasStopped { get; private set; }

        internal bool IsFinished => _finished;

        public ApplyProgressWindow(string heading, string intro, int total)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            HeadingText.Text = heading;
            IntroText.Text = intro;
            _total = Math.Max(1, total);
            CountText.Text = $"0 of {_total}";
            UpdateBar();
            Closed += (_, _) =>
            {
                _closeTimer?.Stop();
                if (!_finished)
                {
                    WasStopped = true;
                    StopRequested?.Invoke(this, EventArgs.Empty);
                }
            };
        }

        internal void SetProgress(int done, int total, string? current = null, string? details = null, string? phase = null)
        {
            if (_finished) return;
            _done = done;
            _total = Math.Max(1, total);
            CountText.Text = $"{done} of {total}";
            PhaseText.Text = phase ?? string.Empty;
            SongText.Text = current ?? string.Empty;
            SongText.Visibility = string.IsNullOrEmpty(current) ? Visibility.Collapsed : Visibility.Visible;
            DetailText.Text = details ?? string.Empty;
            DetailText.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            UpdateBar();
        }

        internal void Finish(string summary, bool stopped = false)
        {
            if (_finished) return;
            _finished = true;
            WasStopped = stopped;
            _closeTimer?.Stop();
            HeadingText.Text = stopped ? "Stopped" : "Done";
            IntroText.Text = summary;
            CountText.Text = string.Empty;
            PhaseText.Text = string.Empty;
            SongText.Visibility = Visibility.Collapsed;
            DetailText.Visibility = Visibility.Collapsed;
            Bar.Width = Track.ActualWidth;
            StopButton.Content = "Close";
            StopButton.IsEnabled = true;
            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(CloseDelaySeconds) };
            _closeTimer.Tick += (_, _) =>
            {
                _closeTimer.Stop();
                try { Close(); } catch { }
            };
            _closeTimer.Start();
        }

        private void UpdateBar()
        {
            var share = (double)_done / _total;
            Bar.Width = Math.Max(0, Track.ActualWidth * Math.Clamp(share, 0, 1));
        }

        private void SizeBar(object? sender = null, SizeChangedEventArgs? e = null) => UpdateBar();

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && IsLoaded)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            if (_finished)
            {
                Close();
                return;
            }
            StopButton.IsEnabled = false;
            StopButton.Content = "Stopping…";
            WasStopped = true;
            StopRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
