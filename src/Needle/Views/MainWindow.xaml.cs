using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Needle.Models;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Views
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly TrayIconService _tray;
        private readonly MediaKeysService _mediaKeys;
        private readonly DrawingImage _iconPrev;
        private readonly DrawingImage _iconPlay;
        private readonly DrawingImage _iconPause;
        private readonly DrawingImage _iconNext;
        private bool _forceExit;
        private Track? _contextTrack;

        public MainWindow()
        {
            InitializeComponent();

            _iconPrev = CreateThumbIcon("M 5,3 L 7,3 L 7,13 L 5,13 Z M 13,3 L 7.5,8 L 13,13 Z");
            _iconPlay = CreateThumbIcon("M 5,2.5 L 14,8 L 5,13.5 Z");
            _iconPause = CreateThumbIcon("M 4,3 L 7,3 L 7,13 L 4,13 Z M 10,3 L 13,3 L 13,13 L 10,13 Z");
            _iconNext = CreateThumbIcon("M 10,3 L 12,3 L 12,13 L 10,13 Z M 4,3 L 9.5,8 L 4,13 Z");

            ThumbPrev.ImageSource = _iconPrev;
            ThumbPlayPause.ImageSource = _iconPlay;
            ThumbNext.ImageSource = _iconNext;

            _vm = new MainViewModel();
            DataContext = _vm;

            _vm.PlaybackVisualStateChanged += (_, _) => UpdateExternalControls();
            _vm.ActiveLyricChanged += OnActiveLyricChanged;
            _vm.RequestPromptExit += (_, _) => ExitApplication();
            _vm.RequestTextPrompt += ShowTextPrompt;

            _tray = new TrayIconService();
            _tray.ShowRequested += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreWindow));
            _tray.PlayPauseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.TogglePlayPause));
            _tray.NextRequested += (_, _) => Dispatcher.BeginInvoke(new Action(() => _vm.SkipNext(false)));
            _tray.PreviousRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.SkipPrevious));
            _tray.ToggleMuteRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.ToggleMute));
            _tray.ExitRequested += (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication));

            _mediaKeys = new MediaKeysService();
            _mediaKeys.PlayPauseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.TogglePlayPause));
            _mediaKeys.PlayRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.Play));
            _mediaKeys.PauseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.Pause));
            _mediaKeys.NextRequested += (_, _) => Dispatcher.BeginInvoke(new Action(() => _vm.SkipNext(false)));
            _mediaKeys.PreviousRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.SkipPrevious));
            _mediaKeys.StopRequested += (_, _) => Dispatcher.BeginInvoke(new Action(_vm.StopPlayback));
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _mediaKeys.Attach(this);
            UpdateExternalControls();
        }

        private void UpdateExternalControls()
        {
            var track = _vm.CurrentTrack;
            var playing = _vm.IsPlaying;

            ThumbPlayPause.ImageSource = playing ? _iconPause : _iconPlay;
            ThumbPlayPause.Description = playing ? "Pause" : "Play";
            TaskbarInfo.Description = track != null
                ? $"{track.Title} — {track.Artist}"
                : "Needle";

            _tray.UpdateState(track?.Title, playing, _vm.IsMuted);
            _mediaKeys.UpdateMetadata(track, playing);
        }

        private void OnActiveLyricChanged(object? sender, int index)
        {
            if (index < 0 || index >= LyricsListBox.Items.Count)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    LyricsListBox.ScrollIntoView(LyricsListBox.Items[index]);
                }
                catch { }
            }));
        }

        private void RestoreWindow()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        private void ExitApplication()
        {
            _forceExit = true;
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized && _vm.MinimizeToTray)
            {
                Hide();
            }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (!_forceExit && _vm.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _mediaKeys.Dispose();
            _tray.Dispose();
            _vm.Dispose();
            Application.Current.Shutdown();
        }

        #region Taskbar Thumbnail Toolbar Handlers

        private void ThumbPrev_Click(object? sender, EventArgs e) => _vm.SkipPrevious();
        private void ThumbPlayPause_Click(object? sender, EventArgs e) => _vm.TogglePlayPause();
        private void ThumbNext_Click(object? sender, EventArgs e) => _vm.SkipNext(false);

        #endregion

        #region Keyboard Shortcuts

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.Right)
                {
                    _vm.SkipNext(false);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Left)
                {
                    _vm.SkipPrevious();
                    e.Handled = true;
                    return;
                }
            }

            // Do not hijack plain keys when typing in a TextBox.
            if (Keyboard.FocusedElement is TextBox)
                return;

            switch (e.Key)
            {
                case Key.Space:
                    _vm.TogglePlayPause();
                    e.Handled = true;
                    break;
                case Key.Right:
                    _vm.SeekBy(5);
                    e.Handled = true;
                    break;
                case Key.Left:
                    _vm.SeekBy(-5);
                    e.Handled = true;
                    break;
                case Key.M:
                    _vm.ToggleMute();
                    e.Handled = true;
                    break;
                case Key.S:
                    _vm.ToggleShuffle();
                    e.Handled = true;
                    break;
                case Key.R:
                    _vm.CycleRepeat();
                    e.Handled = true;
                    break;
            }
        }

        #endregion

        #region Mouse & Seek Handlers

        private void TrackRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is Track track)
            {
                _vm.PlayTrackCommand.Execute(track);
                e.Handled = true;
            }
        }

        private void QueueRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is Track track)
            {
                _vm.PlayQueueTrackCommand.Execute(track);
                e.Handled = true;
            }
        }

        private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _vm.BeginUserSeek();
        }

        private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _vm.EndUserSeek(SeekSlider.Value);
        }

        #endregion

        #region Context Menu

        private void TrackContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu menu) return;
            _contextTrack = (menu.PlacementTarget as FrameworkElement)?.DataContext as Track;

            foreach (var obj in menu.Items)
            {
                if (obj is MenuItem mi && mi.Header?.ToString() == "Add to Playlist")
                {
                    mi.Items.Clear();
                    if (_vm.Playlists.Count == 0)
                    {
                        mi.Items.Add(new MenuItem { Header = "(No playlists yet)", IsEnabled = false });
                    }
                    else
                    {
                        foreach (var pl in _vm.Playlists)
                        {
                            var captured = pl;
                            var sub = new MenuItem { Header = pl.Name };
                            sub.Click += (_, _) =>
                            {
                                if (_contextTrack != null)
                                    _vm.AddTrackToPlaylist(captured, _contextTrack);
                            };
                            mi.Items.Add(sub);
                        }
                    }
                    break;
                }
            }
        }

        private void CtxPlay_Click(object sender, RoutedEventArgs e)
        {
            if (_contextTrack != null) _vm.PlayTrackCommand.Execute(_contextTrack);
        }

        private void CtxPlayNext_Click(object sender, RoutedEventArgs e)
        {
            if (_contextTrack != null) _vm.PlayNextCommand.Execute(_contextTrack);
        }

        private void CtxAddToQueue_Click(object sender, RoutedEventArgs e)
        {
            if (_contextTrack != null) _vm.AddToQueueCommand.Execute(_contextTrack);
        }

        private void CtxFavorite_Click(object sender, RoutedEventArgs e)
        {
            if (_contextTrack != null) _vm.ToggleFavoriteCommand.Execute(_contextTrack);
        }

        #endregion

        private string? ShowTextPrompt(string title, string label, string defaultValue)
        {
            var dlg = new PromptDialog(title, label, defaultValue) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.ResponseText : null;
        }

        private static DrawingImage CreateThumbIcon(string pathData)
        {
            var geometry = Geometry.Parse(pathData);
            var brush = new SolidColorBrush(Color.FromRgb(240, 242, 247));
            var drawing = new GeometryDrawing(brush, null, geometry);
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
            group.Children.Add(drawing);
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }
    }
}
