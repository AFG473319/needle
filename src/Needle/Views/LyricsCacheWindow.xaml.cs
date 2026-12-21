using System;
using System.Windows;
using System.Windows.Controls;

namespace Needle.Views
{
    /// <summary>
    /// Modeless progress for the bulk lyrics pass: playback and the main window stay usable
    /// while it runs in the background. Stop (or closing) cancels through StopRequested.
    /// </summary>
    public partial class LyricsCacheWindow : Window
    {
        private bool _finished;
        private int _done;
        private int _total;

        public event EventHandler? StopRequested;

        public LyricsCacheWindow(string intro)
        {
            InitializeComponent();
            IntroText.Text = intro;
            Closed += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);
        }

        internal void SetProgress(int done, int total, int cached, int notFound)
        {
            _done = done;
            _total = total;
            CountText.Text = $"{done} of {total}";
            StatusText.Text = $"{cached} cached · {notFound} not found";
            SizeBar();
        }

        internal void Finish(string summary)
        {
            _finished = true;
            StatusText.Text = summary;
            StopButton.Content = "Close";
            StopButton.IsEnabled = true;
        }

        private void SizeBar(object? sender = null, SizeChangedEventArgs? e = null)
        {
            var share = _total > 0 ? (double)_done / _total : 0;
            Bar.Width = Math.Max(0, Track.ActualWidth * Math.Min(1, Math.Max(0, share)));
        }

        private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed && IsLoaded)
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
            StopRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
