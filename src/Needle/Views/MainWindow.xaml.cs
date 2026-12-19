using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using PopupPlacement = System.Windows.Controls.Primitives.CustomPopupPlacement;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Needle.Controls;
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
        private readonly ImageSource _iconPrev;
        private readonly ImageSource _iconPlay;
        private readonly ImageSource _iconPause;
        private readonly ImageSource _iconNext;
        private readonly DispatcherTimer _toastTimer;
        private bool _forceExit;

        public MainWindow()
        {
            InitializeComponent();

            // Open inside the usable screen area, even on small or heavily scaled displays
            var workArea = SystemParameters.WorkArea;
            Width = Math.Min(Width, workArea.Width - 24);
            Height = Math.Min(Height, workArea.Height - 24);
            MinWidth = Math.Min(MinWidth, workArea.Width - 24);
            MinHeight = Math.Min(MinHeight, workArea.Height - 24);

            _iconPrev = CreateThumbIcon("I.Prev");
            _iconPlay = CreateThumbIcon("I.Play");
            _iconPause = CreateThumbIcon("I.Pause");
            _iconNext = CreateThumbIcon("I.Next");

            ThumbPrev.ImageSource = _iconPrev;
            ThumbPlayPause.ImageSource = _iconPlay;
            ThumbNext.ImageSource = _iconNext;

            _vm = new MainViewModel();
            DataContext = _vm;

            _vm.PlaybackVisualStateChanged += (_, _) => UpdateExternalControls();
            _vm.ActiveLyricChanged += OnActiveLyricChanged;
            _vm.RequestPromptExit += (_, _) => ExitApplication();
            _vm.RequestTextPrompt += ShowTextPrompt;
            _vm.PropertyChanged += OnViewModelPropertyChanged;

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

            QueuePopup.CustomPopupPlacementCallback = PlaceQueuePopup;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)));
            };
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _mediaKeys.Attach(this);
            UpdateExternalControls();
            UpdateNowPlayingBackdrop();
        }

        // Dark caption bar to match the window's own dark surfaces
        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var dark = 1;
            _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentArtwork))
                UpdateNowPlayingBackdrop();
            else if (e.PropertyName == nameof(MainViewModel.StatusMessage))
                ShowToast(_vm.StatusMessage);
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

        #region Notices and backdrop

        private void ShowToast(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            ToastText.Text = message;
            Toast.BeginAnimation(OpacityProperty, null);
            Toast.Opacity = 0;
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // The Now Playing view is tinted with the average colour of the cover.
        private void UpdateNowPlayingBackdrop()
        {
            var baseColor = (Color)FindResource("BgBaseColor");
            var tint = Blend(AverageColor(_vm.CurrentArtwork), baseColor, 0.34);
            var brush = new LinearGradientBrush(tint, baseColor, new Point(0, 0), new Point(0.15, 1));
            brush.Freeze();
            NowPlayingBackdrop.Background = brush;
        }

        private static Color AverageColor(BitmapSource? bitmap)
        {
            if (bitmap == null || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                return Color.FromRgb(0x27, 0x23, 0x20);

            try
            {
                const int size = 12;
                var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                var small = new TransformedBitmap(bgra, new ScaleTransform((double)size / bgra.PixelWidth, (double)size / bgra.PixelHeight));
                var pixels = new byte[size * size * 4];
                small.CopyPixels(pixels, size * 4, 0);

                double r = 0, g = 0, b = 0, weight = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var blue = pixels[i];
                    var green = pixels[i + 1];
                    var red = pixels[i + 2];
                    // Colourful pixels say more about a cover than near-black ones do.
                    var max = Math.Max(red, Math.Max(green, blue)) / 255.0;
                    var min = Math.Min(red, Math.Min(green, blue)) / 255.0;
                    var w = 0.15 + (max - min);
                    r += red * w;
                    g += green * w;
                    b += blue * w;
                    weight += w;
                }

                return weight <= 0
                    ? Color.FromRgb(0x27, 0x23, 0x20)
                    : Color.FromRgb((byte)(r / weight), (byte)(g / weight), (byte)(b / weight));
            }
            catch (Exception)
            {
                return Color.FromRgb(0x27, 0x23, 0x20);
            }
        }

        private static Color Blend(Color color, Color toward, double amount)
            => Color.FromRgb(
                (byte)(color.R * amount + toward.R * (1 - amount)),
                (byte)(color.G * amount + toward.G * (1 - amount)),
                (byte)(color.B * amount + toward.B * (1 - amount)));

        #endregion

        #region Lyrics

        private void OnActiveLyricChanged(object? sender, int index)
        {
            if (index < 0 || index >= LyricsList.Items.Count)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                LyricsList.UpdateLayout();
                if (LyricsList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement line)
                    return;

                var top = line.TransformToVisual(LyricsScroller).Transform(new Point(0, 0)).Y + LyricsScroller.VerticalOffset;
                LyricsScroller.ScrollToVerticalOffset(top - LyricsScroller.ViewportHeight / 2 + line.ActualHeight / 2);
            }), DispatcherPriority.Background);
        }

        #endregion

        #region Window state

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
                Hide();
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

        #endregion

        #region Taskbar thumbnail toolbar

        private void ThumbPrev_Click(object? sender, EventArgs e) => _vm.SkipPrevious();
        private void ThumbPlayPause_Click(object? sender, EventArgs e) => _vm.TogglePlayPause();
        private void ThumbNext_Click(object? sender, EventArgs e) => _vm.SkipNext(false);

        // The toolbar buttons use the same line icons as the window, drawn in the off-white text colour.
        private static ImageSource CreateThumbIcon(string geometryKey)
        {
            var geometry = (Geometry)Application.Current.FindResource(geometryKey);
            var brush = new SolidColorBrush(Color.FromRgb(0xF3, 0xEE, 0xE5));
            var pen = new Pen(brush, 1.7)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
            group.Children.Add(new GeometryDrawing(brush, pen, geometry));
            group.Transform = new TransformGroup
            {
                Children = { new ScaleTransform(14.0 / 24, 14.0 / 24), new TranslateTransform(1, 1) }
            };

            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }

        #endregion

        #region Keyboard

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            if (ctrl && e.Key == Key.F)
            {
                if (SearchBox.IsVisible)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
                return;
            }

            // Let the caret have the arrow keys while typing.
            if (Keyboard.FocusedElement is TextBox)
                return;

            if (e.Key == Key.Escape)
            {
                if (CloseTopPanel())
                    e.Handled = true;
                return;
            }

            if (ctrl)
            {
                if (e.Key == Key.Right)
                {
                    _vm.SkipNext(false);
                    e.Handled = true;
                }
                else if (e.Key == Key.Left)
                {
                    _vm.SkipPrevious();
                    e.Handled = true;
                }
                return;
            }

            // Arrow keys and Enter belong to a list that has the focus.
            if (Keyboard.FocusedElement is ListBoxItem && e.Key is Key.Left or Key.Right or Key.Enter or Key.Up or Key.Down)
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

        private bool CloseTopPanel()
        {
            if (_vm.IsQueueOpen)
            {
                _vm.IsQueueOpen = false;
                return true;
            }

            if (_vm.CurrentPage == NavPage.NowPlaying)
            {
                _vm.ToggleNowPlayingCommand.Execute(null);
                return true;
            }

            if (_vm.IsSearching)
            {
                _vm.SearchQuery = string.Empty;
                return true;
            }

            return false;
        }

        private void TrackList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;

            var selected = SelectedTracks();
            if (selected.Count == 0)
                return;

            e.Handled = true;
            _vm.PlayTracks(selected, selected[0]);
        }

        #endregion

        #region Search box

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var empty = SearchBox.Text.Length == 0;
            SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            SearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
            => SearchPill.BorderBrush = (Brush)FindResource(SearchBox.IsKeyboardFocused ? "TextTertiary" : "BorderHairline");

        #endregion

        #region Seek

        private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            => _vm.BeginUserSeek();

        private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.EndUserSeek(SeekSlider.Value);

        #endregion

        #region Track lists

        private List<Track> SelectedTracks() => TrackList.SelectedItems.Cast<Track>().ToList();

        private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return;

            e.Handled = true;
            var selected = SelectedTracks();
            if (selected.Count > 1)
                _vm.PlayTracks(selected, track);
            else
                _vm.PlayTrackCommand.Execute(track);
        }

        private void QueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is Track track)
            {
                e.Handled = true;
                _vm.PlayQueueTrackCommand.Execute(track);
            }
        }

        private void TrackList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return; // the empty area under the rows has no menu

            // A right-click on a row that is not part of the selection selects that row instead
            if (!TrackList.SelectedItems.Contains(track))
                TrackList.SelectedItem = track;

            var tracks = SelectedTracks();
            var allFavorite = tracks.All(t => t.IsFavorite);
            var one = tracks.Count == 1;

            var menu = new ContextMenu();
            menu.Items.Add(Item(one ? "Play" : $"Play {tracks.Count} tracks", "I.Play", () => _vm.PlayTracks(tracks, track)));
            menu.Items.Add(Item(one ? "Play next" : $"Play {tracks.Count} tracks next", "I.PlayNext", () => _vm.PlayTracksNext(tracks)));
            menu.Items.Add(Item(one ? "Add to queue" : $"Add {tracks.Count} tracks to queue", "I.AddToQueue", () => _vm.AddTracksToQueue(tracks)));
            menu.Items.Add(PlaylistMenu(tracks));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(allFavorite ? "Remove from Favorites" : "Add to Favorites", "I.Heart", () => _vm.SetTracksFavorite(tracks, !allFavorite)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Show in folder", "I.FolderOpen", () => ShowInFolder(track)));

            if (_vm.IsPlaylistPage)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(one ? "Remove from this playlist" : $"Remove {tracks.Count} tracks from this playlist", "I.Minus",
                    () => _vm.RemoveTracksFromSelectedPlaylist(tracks)));
            }

            TrackList.ContextMenu = menu;
        }

        private void QueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return;

            var tracks = QueueList.SelectedItems.Cast<Track>().ToList();
            if (tracks.Count == 0)
                tracks.Add(track);

            var one = tracks.Count == 1;
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play now", "I.Play", () => _vm.PlayQueueTrackCommand.Execute(track)));
            menu.Items.Add(Item(one ? "Remove from queue" : $"Remove {tracks.Count} tracks from queue", "I.Minus",
                () => { foreach (var t in tracks) _vm.RemoveFromQueueCommand.Execute(t); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clear queue", "I.Trash", () => _vm.ClearQueueCommand.Execute(null)));
            QueueList.ContextMenu = menu;
        }

        private static void ShowInFolder(Track track)
        {
            if (!File.Exists(track.FilePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.FilePath}\"") { UseShellExecute = true });
            }
            catch (Exception)
            {
                // Explorer could not be opened; nothing else to do.
            }
        }

        #endregion

        #region Playlists in the sidebar

        private void PlaylistSidebar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is Playlist playlist)
                _vm.OpenPlaylistCommand.Execute(playlist);
        }

        private void PlaylistSidebar_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not Playlist playlist)
                return;

            var menu = new ContextMenu();
            menu.Items.Add(Item("Play", "I.Play", () => _vm.PlayPlaylistCommand.Execute(playlist)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename", "I.Edit", () => _vm.RenamePlaylistCommand.Execute(playlist)));
            menu.Items.Add(Item("Delete", "I.Trash", () => DeletePlaylist(playlist!)));
            PlaylistSidebar.ContextMenu = menu;
        }

        private void DeletePlaylist(Playlist playlist)
        {
            var dialog = new ConfirmDialog(
                "Delete playlist?",
                $"“{playlist.Name}” will be removed. The songs themselves stay in your library.",
                "Delete",
                danger: true);
            if (dialog.ShowDialog() == true)
                _vm.DeletePlaylistCommand.Execute(playlist);
        }

        // The "more" button next to a page's play button
        private void PageMoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.IsPlaylistPage)
            {
                var playlist = _vm.SelectedPlaylist;
                var menu = new ContextMenu { PlacementTarget = PageMoreButton, Placement = PlacementMode.Bottom };
                menu.Items.Add(Item("Play", "I.Play", () => _vm.PlayPlaylistCommand.Execute(playlist)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Rename", "I.Edit", () => _vm.RenamePlaylistCommand.Execute(playlist)));
                menu.Items.Add(Item("Delete", "I.Trash", () => DeletePlaylist(playlist!)));
                menu.IsOpen = true;
                return;
            }

            var tracks = _vm.IsAlbumPage ? _vm.SelectedAlbum?.Tracks
                : _vm.IsArtistPage ? _vm.SelectedArtist?.Tracks
                : _vm.SelectedFolder?.Tracks;
            if (tracks == null || tracks.Count == 0)
                return;

            var pageMenu = new ContextMenu { PlacementTarget = PageMoreButton, Placement = PlacementMode.Bottom };
            pageMenu.Items.Add(Item($"Play {tracks.Count} tracks next", "I.PlayNext", () => _vm.PlayTracksNext(tracks)));
            pageMenu.Items.Add(Item($"Add {tracks.Count} tracks to queue", "I.AddToQueue", () => _vm.AddTracksToQueue(tracks)));
            pageMenu.Items.Add(PlaylistMenu(tracks));
            pageMenu.IsOpen = true;
        }

        private MenuItem PlaylistMenu(IReadOnlyList<Track> tracks)
        {
            var menu = new MenuItem { Header = "Add to playlist", Icon = MenuIcon("I.PlaylistPlus") };

            if (_vm.Playlists.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No playlists yet", IsEnabled = false });
                menu.Items.Add(Item("New playlist…", "I.Plus", () =>
                {
                    _vm.CreatePlaylistCommand.Execute(null);
                    if (_vm.SelectedPlaylist != null)
                        _vm.AddTracksToPlaylist(_vm.SelectedPlaylist, tracks);
                }));
                return menu;
            }

            foreach (var playlist in _vm.Playlists)
            {
                var target = playlist;
                var item = new MenuItem { Header = target.Name };
                item.Click += (_, _) => _vm.AddTracksToPlaylist(target, tracks);
                menu.Items.Add(item);
            }

            return menu;
        }

        private void WrappedMonthly_Click(object sender, RoutedEventArgs e) => _vm.WrappedRangeType = WrappedRangeType.Month;

        private void WrappedYearly_Click(object sender, RoutedEventArgs e) => _vm.WrappedRangeType = WrappedRangeType.Year;

        #endregion

        #region Popups above the player bar

        private void SleepButton_Click(object sender, RoutedEventArgs e)
        {
            SleepMenu.PlacementTarget = PlayerBar;
            SleepMenu.Placement = PlacementMode.Custom;
            SleepMenu.CustomPopupPlacementCallback = PlaceSleepMenu;
            SleepMenu.IsOpen = true;
        }

        private PopupPlacement[] PlaceSleepMenu(Size popupSize, Size targetSize, Point offset)
        {
            var right = SleepButton.TransformToVisual(PlayerBar).Transform(new Point(SleepButton.ActualWidth, 0)).X;
            return new[] { new PopupPlacement(new Point(right - popupSize.Width, -popupSize.Height - 8), System.Windows.Controls.Primitives.PopupPrimaryAxis.Vertical) };
        }

        private PopupPlacement[] PlaceQueuePopup(Size popupSize, Size targetSize, Point offset)
            => new[] { new PopupPlacement(new Point(targetSize.Width - popupSize.Width - 12, -popupSize.Height - 8), System.Windows.Controls.Primitives.PopupPrimaryAxis.Vertical) };

        #endregion

        #region Dialogs and helpers

        private string? ShowTextPrompt(string title, string label, string defaultValue)
        {
            var dialog = new PromptDialog(title, label, defaultValue) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.ResponseText : null;
        }

        private static MenuItem Item(string header, string iconKey, Action action)
        {
            var item = new MenuItem { Header = header, Icon = MenuIcon(iconKey) };
            item.Click += (_, _) => action();
            return item;
        }

        private static Icon MenuIcon(string geometryKey)
            => new()
            {
                Data = (Geometry)Application.Current.FindResource(geometryKey),
                Width = 16,
                Height = 16
            };

        private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T match)
                    return match;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        #endregion
    }
}
