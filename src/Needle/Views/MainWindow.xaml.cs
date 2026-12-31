using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The application window: it hosts the sidebar, the pages, the player bar and Now Playing.</summary>
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly TrayIconService? _tray;
        private readonly MediaKeysService? _mediaKeys;
        internal bool HarnessMode { get; }
        internal string? HarnessDataDirectory { get; }
        private ImageSource? _iconPrev;
        private ImageSource? _iconPlay;
        private ImageSource? _iconPause;
        private ImageSource? _iconNext;
        private ImageSource? _iconHeart;
        private ImageSource? _iconHeartFilled;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _windowSaveTimer;
        private Rect _normalBounds;
        private WindowState _stateBeforeMinimize = WindowState.Normal;
        private bool _restoringPlacement;
        private bool _pendingMaximized;
        private bool _forceExit;

        public MainWindow(bool harnessMode = false, string? dataDir = null)
        {
            HarnessMode = harnessMode;
            HarnessDataDirectory = dataDir;
            InitializeComponent();
            Needle.App.Trace("MainWindow.InitializeComponent");

            // Open inside the usable screen area, even on small or heavily scaled displays
            var workArea = SystemParameters.WorkArea;
            // An RDP reconnect or extreme DPI transition can briefly report a tiny work area;
            // Math.Min(x, negative) would otherwise set an invalid MinWidth/Height.
            var availableWidth = Math.Max(100, workArea.Width - 24);
            var availableHeight = Math.Max(100, workArea.Height - 24);
            Width = double.IsFinite(Width) ? Math.Min(Width, availableWidth) : availableWidth;
            Height = double.IsFinite(Height) ? Math.Min(Height, availableHeight) : availableHeight;
            MinWidth = Math.Min(MinWidth, availableWidth);
            MinHeight = Math.Min(MinHeight, availableHeight);

            // The taskbar thumbnail icons are drawn after the first frame; building them here
            // would delay the window becoming visible.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                InitTaskbarIcons();
                UpdateExternalControls();
            }));

            Needle.App.Trace("MainWindow.after ctor prep");
            var harnessDb = harnessMode && !string.IsNullOrWhiteSpace(dataDir)
                ? System.IO.Path.Combine(dataDir, "needle.db")
                : null;
            _vm = new MainViewModel(harnessDb);
            Needle.App.Trace("MainWindow.new MainViewModel");
            DataContext = _vm;
            SyncPages();
            SyncOverlays();
            Needle.App.Trace("MainWindow.SyncPages");

            _windowSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _windowSaveTimer.Tick += (_, _) =>
            {
                _windowSaveTimer.Stop();
                try { SaveWindowPlacementNow(); } catch { }
            };

            if (!HarnessMode)
                RestoreWindowPlacement();
            LocationChanged += (_, _) => OnWindowBoundsChanged();
            SizeChanged += (_, _) => OnWindowBoundsChanged();

            _vm.PlaybackVisualStateChanged += (_, _) => UpdateExternalControls();
            _vm.RequestPromptExit += (_, _) => ExitApplication();
            _vm.RequestTextPrompt += ShowTextPrompt;
            _vm.PropertyChanged += OnViewModelPropertyChanged;

            if (!HarnessMode)
            {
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

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)));
            };
        }

        public override void OnApplyTemplate()
        {
            Needle.App.Trace("OnApplyTemplate start");
            base.OnApplyTemplate();
            Needle.App.Trace("OnApplyTemplate end");
        }

        protected override void OnInitialized(EventArgs e)
        {
            Needle.App.Trace("OnInitialized");
            base.OnInitialized(e);
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Needle.App.Trace("Window_Loaded");
            UpdateExternalControls();
        }

        private void InitTaskbarIcons()
        {
            Needle.App.Trace("InitTaskbarIcons");
            if (_iconPlay != null)
                return;
            _iconPrev = CreateThumbIcon("I.Prev");
            _iconPlay = CreateThumbIcon("I.Play");
            _iconPause = CreateThumbIcon("I.Pause");
            _iconNext = CreateThumbIcon("I.Next");
            _iconHeart = CreateThumbIcon("I.Heart");
            _iconHeartFilled = CreateThumbIcon("I.Heart", filled: true);

            ThumbPrev.ImageSource = _iconPrev;
            ThumbPlayPause.ImageSource = _iconPlay;
            ThumbNext.ImageSource = _iconNext;
            ThumbFavorite.ImageSource = _iconHeart;
        }

        private bool _restoredQueueLoadScheduled;

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            Needle.App.Trace("Window_ContentRendered");
            if (_restoredQueueLoadScheduled)
                return;
            _restoredQueueLoadScheduled = true;
            // Start background artwork once the first frame is on screen.
            var renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            renderTimer.Tick += (_, _) =>
            {
                renderTimer.Stop();
                _vm.NotifyWindowRendered();
            };
            renderTimer.Start();
            // Let the first frame settle before the paused queue opens the audio device.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _vm.EnsureRestoredQueueLoaded();
            };
            timer.Start();
        }

        // Dark caption bar to match the window's own dark surfaces; also the earliest point
        // where the HWND exists, so media keys and SMTC hook in even for --minimized launches.
        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            Needle.App.Trace("Window_SourceInitialized");
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var dark = 1;
            _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
            if (!HarnessMode)
            {
                try { _mediaKeys!.Attach(this); } catch { }
                UpdateExternalControls();
            }
            Needle.App.Trace("Window_SourceInitialized end");
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.StatusMessage))
                ShowToast(_vm.StatusMessage);
            else if (PageStatePropertyNames.Contains(e.PropertyName ?? string.Empty))
                SyncPages();
            else if (e.PropertyName is nameof(MainViewModel.IsDetailPanelOpen) or nameof(MainViewModel.ShowNowPlaying))
                SyncOverlays();
        }

        // Page controls are heavy to parse and build; each one is created the first time its
        // page state becomes visible, then kept so selection, scroll and search state survive
        // navigation. The order matches the original layer stack: the empty-library and
        // welcome overlays sit above the browsing pages.
        private static readonly string[] PageStatePropertyNames =
        {
            nameof(MainViewModel.ShowHome), nameof(MainViewModel.ShowListPage), nameof(MainViewModel.ShowAlbumsGrid),
            nameof(MainViewModel.ShowArtistsGrid), nameof(MainViewModel.ShowFoldersGrid), nameof(MainViewModel.ShowPlaylistsHome),
            nameof(MainViewModel.ShowWrapped), nameof(MainViewModel.ShowSettings), nameof(MainViewModel.ShowDownload),
            nameof(MainViewModel.ShowWelcome), nameof(MainViewModel.ShowLibraryEmpty)
        };

        private readonly Dictionary<string, FrameworkElement> _pages = new();

        private void SyncPages()
        {
            if (PageHost == null)
                return;
            EnsurePage(nameof(MainViewModel.ShowHome), 0, _vm.ShowHome, () => new Pages.HomePage());
            EnsurePage(nameof(MainViewModel.ShowListPage), 1, _vm.ShowListPage, () => new Pages.ListPage());
            EnsurePage(nameof(MainViewModel.ShowAlbumsGrid), 2, _vm.ShowAlbumsGrid, () => new Pages.AlbumsPage());
            EnsurePage(nameof(MainViewModel.ShowArtistsGrid), 3, _vm.ShowArtistsGrid, () => new Pages.ArtistsPage());
            EnsurePage(nameof(MainViewModel.ShowFoldersGrid), 4, _vm.ShowFoldersGrid, () => new Pages.FoldersPage());
            EnsurePage(nameof(MainViewModel.ShowPlaylistsHome), 5, _vm.ShowPlaylistsHome, () => new Pages.PlaylistsHomePage());
            EnsurePage(nameof(MainViewModel.ShowWrapped), 6, _vm.ShowWrapped, () => new Pages.WrappedPage());
            EnsurePage(nameof(MainViewModel.ShowSettings), 7, _vm.ShowSettings, () => new Pages.SettingsPage());
            EnsurePage(nameof(MainViewModel.ShowDownload), 8, _vm.ShowDownload, () => new Pages.DownloadPage());
            EnsurePage(nameof(MainViewModel.ShowWelcome), 9, _vm.ShowWelcome, () => new Pages.WelcomePage());
            EnsurePage(nameof(MainViewModel.ShowLibraryEmpty), 10, _vm.ShowLibraryEmpty, () => new Pages.LibraryEmptyPage());
        }

        private DetailPanelView? _detailPanelView;
        private NowPlayingView? _nowPlayingView;

        // The detail panel and the full-window Now Playing overlay are only built when first opened.
        private void SyncOverlays()
        {
            if (_vm.IsDetailPanelOpen && _detailPanelView == null)
            {
                _detailPanelView = new DetailPanelView { DataContext = _vm };
                DetailPanelHost.Children.Add(_detailPanelView);
            }
            if (_vm.ShowNowPlaying && _nowPlayingView == null)
            {
                _nowPlayingView = new NowPlayingView { DataContext = _vm };
                NowPlayingHost.Children.Add(_nowPlayingView);
            }
        }

        private void EnsurePage(string key, int order, bool visible, Func<FrameworkElement> create)
        {
            if (!visible || _pages.ContainsKey(key))
                return;
            var page = create();
            _pages[key] = page;
            var index = 0;
            foreach (var other in _pages.Keys)
            {
                if (other != key && PageOrder(other) < order)
                    index++;
            }
            PageHost.Children.Insert(index, page);
        }

        private static int PageOrder(string key) => key switch
        {
            nameof(MainViewModel.ShowHome) => 0,
            nameof(MainViewModel.ShowListPage) => 1,
            nameof(MainViewModel.ShowAlbumsGrid) => 2,
            nameof(MainViewModel.ShowArtistsGrid) => 3,
            nameof(MainViewModel.ShowFoldersGrid) => 4,
            nameof(MainViewModel.ShowPlaylistsHome) => 5,
            nameof(MainViewModel.ShowWrapped) => 6,
            nameof(MainViewModel.ShowSettings) => 7,
            nameof(MainViewModel.ShowDownload) => 8,
            nameof(MainViewModel.ShowWelcome) => 9,
            nameof(MainViewModel.ShowLibraryEmpty) => 10,
            _ => 11
        };

        private void UpdateExternalControls()
        {
            if (HarnessMode)
                return;

            var track = _vm.CurrentTrack;
            var playing = _vm.IsPlaying;

            if (_iconPlay != null)
            {
                ThumbPlayPause.ImageSource = playing ? _iconPause : _iconPlay;
                var isFavorite = track?.IsFavorite == true;
                ThumbFavorite.ImageSource = isFavorite ? _iconHeartFilled : _iconHeart;
            }
            ThumbPlayPause.Description = playing ? "Pause" : "Play";
            var favorite = track?.IsFavorite == true;
            ThumbFavorite.Description = favorite ? "Remove from Favorites" : "Add to Favorites";
            TaskbarInfo.Description = track != null
                ? $"{track.Title} — {track.Artist}"
                : "Needle";

            _tray!.UpdateState(track?.Title, playing, _vm.IsMuted);
            _mediaKeys!.UpdateMetadata(track, playing);
            AudioSessionTitleService.SetTitle(track == null ? null : $"{track.Title} — {track.Artist}");
        }

        #region Notices

        private void ShowToast(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            ToastText.Text = message;
            // The shadow is made on the first notice so the first frame does not render it.
            Toast.Effect ??= new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.5, RenderingBias = RenderingBias.Performance };
            Toast.BeginAnimation(OpacityProperty, null);
            Toast.Opacity = 0;
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            _toastTimer.Stop();
            // Longer summaries (skips, failures) need time to read instead of vanishing after 2.6s.
            _toastTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(2600 + message.Length * 35, 2600, 9000));
            _toastTimer.Start();
        }

        #endregion

        #region Window state

        /// <summary>Applies the saved placement, or opens maximized when nothing is saved yet. Falls back to a centered default when the saved rect is no longer on any screen.</summary>
        private void RestoreWindowPlacement()
        {
            var saved = _vm.WindowPlacement;
            var isMaximized = saved.IsMaximized;
            Rect normalBounds;

            var workArea = SystemParameters.WorkArea;
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

            if (saved.Left is double left && saved.Top is double top && saved.Width is double width && saved.Height is double height
                && IsUsablePlacement(left, top, width, height, screen))
            {
                width = Math.Min(width, Math.Max(MinWidth, screen.Width));
                height = Math.Min(height, Math.Max(MinHeight, screen.Height));
                // Keep the title bar reachable when part of the rect is off-screen. On a very
                // narrow/short virtual screen the computed bounds can cross; Math.Clamp would throw.
                var minLeft = screen.Left - width + 100;
                var maxLeft = screen.Right - 100;
                if (minLeft <= maxLeft)
                    left = Math.Clamp(left, minLeft, maxLeft);
                var minTop = screen.Top;
                var maxTop = screen.Bottom - 40;
                if (minTop <= maxTop)
                    top = Math.Clamp(top, minTop, maxTop);
                normalBounds = new Rect(left, top, width, height);
            }
            else
            {
                isMaximized = isMaximized || saved.Left == null;
                normalBounds = new Rect(
                    workArea.Left + (workArea.Width - Width) / 2,
                    workArea.Top + (workArea.Height - Height) / 2,
                    Width, Height);
            }

            _restoringPlacement = true;
            try
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = normalBounds.Left;
                Top = normalBounds.Top;
                Width = normalBounds.Width;
                Height = normalBounds.Height;
                _normalBounds = normalBounds;
                _stateBeforeMinimize = isMaximized ? WindowState.Maximized : WindowState.Normal;
                _pendingMaximized = isMaximized;
            }
            finally
            {
                _restoringPlacement = false;
            }

            // Maximizing before the first Show() throws when ShowActivated is false, so apply it once loaded.
            if (_pendingMaximized)
                Loaded += Window_LoadedRestorePlacement;
        }

        private void Window_LoadedRestorePlacement(object sender, RoutedEventArgs e)
        {
            Loaded -= Window_LoadedRestorePlacement;
            _pendingMaximized = false;
            WindowState = WindowState.Maximized;
        }

        private static bool IsUsablePlacement(double left, double top, double width, double height, Rect screen)
        {
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height)
                || width <= 0 || height <= 0)
                return false;

            var visible = Rect.Intersect(new Rect(left, top, width, height), screen);
            return !visible.IsEmpty && visible.Width >= 100 && visible.Height >= 40;
        }

        private (Rect NormalBounds, bool IsMaximized) CaptureWindowPlacement()
        {
            if (WindowState == WindowState.Maximized)
            {
                var restore = RestoreBounds;
                var normal = !restore.IsEmpty && restore.Width > 0 && restore.Height > 0 ? restore : _normalBounds;
                return (normal, true);
            }

            if (_pendingMaximized)
                return (_normalBounds, true);

            if (WindowState == WindowState.Normal)
                return (new Rect(Left, Top, Width, Height), false);

            // Minimized: keep the last bounds and state from before minimizing.
            return (_normalBounds, _stateBeforeMinimize == WindowState.Maximized);
        }

        private void OnWindowBoundsChanged()
        {
            if (_restoringPlacement || _pendingMaximized || WindowState == WindowState.Minimized)
                return;

            var (normalBounds, isMaximized) = CaptureWindowPlacement();
            _normalBounds = normalBounds;
            _stateBeforeMinimize = isMaximized ? WindowState.Maximized : WindowState.Normal;

            _windowSaveTimer.Stop();
            _windowSaveTimer.Start();
        }

        private void SaveWindowPlacementNow()
        {
            _windowSaveTimer.Stop();
            if (HarnessMode)
                return;

            var (bounds, isMaximized) = CaptureWindowPlacement();
            if (bounds.Width <= 0 || bounds.Height <= 0
                || !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top)
                || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
                return;

            _normalBounds = bounds;
            _vm.SaveWindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, isMaximized);
        }

        private void RestoreWindow()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = _stateBeforeMinimize;
            Activate();
        }

        private void ExitApplication()
        {
            _forceExit = true;
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowState != WindowState.Minimized)
            {
                OnWindowBoundsChanged();
                // Maximize/restore are rare actions; save right away instead of waiting for the debounce timer.
                SaveWindowPlacementNow();
            }

            if (WindowState == WindowState.Minimized && _vm.MinimizeToTray)
                Hide();
        }

        /// <summary>Flush pending history, queue position and window placement on logoff/shutdown.</summary>
        internal void FlushBeforeExit()
        {
            // Session ending is final: do not let CloseToTray cancel the close after the VM is disposed.
            _forceExit = true;
            try { SaveWindowPlacementNow(); } catch { }
            try { _vm.Dispose(); } catch { }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (!_forceExit && _vm.CloseToTray)
            {
                try { SaveWindowPlacementNow(); } catch { }
                e.Cancel = true;
                Hide();
                return;
            }

            try { SaveWindowPlacementNow(); } catch { }
            try { _mediaKeys?.Dispose(); } catch { }
            try { _tray?.Dispose(); } catch { }
            try { _vm.Dispose(); } catch { }
            Application.Current.Shutdown();
        }

        #endregion

        #region Taskbar thumbnail toolbar

        private void ThumbPrev_Click(object? sender, EventArgs e) => _vm.SkipPrevious();
        private void ThumbPlayPause_Click(object? sender, EventArgs e) => _vm.TogglePlayPause();
        private void ThumbNext_Click(object? sender, EventArgs e) => _vm.SkipNext(false);
        private void ThumbFavorite_Click(object? sender, EventArgs e) => _vm.ToggleCurrentFavoriteCommand.Execute(null);

        // The toolbar buttons use the same line icons as the window, drawn in the off-white text colour.
        private static ImageSource CreateThumbIcon(string geometryKey, bool filled = false)
        {
            var geometry = Application.Current?.TryFindResource(geometryKey) as Geometry ?? Geometry.Empty;
            var brush = new SolidColorBrush(Color.FromRgb(0xF3, 0xEE, 0xE5));
            var pen = new Pen(brush, 1.7)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };

            var group = new DrawingGroup();
            group.Children.Add(filled
                ? new GeometryDrawing(brush, null, geometry)
                : new GeometryDrawing(brush, pen, geometry));

            // Centre the glyph's bounds in the 16px canvas; the play triangle also shifts by its
            // centroid offset (a sixth of its width) so it sits optically in the middle.
            // A missing resource leaves an empty geometry with infinite bounds; skip the transform
            // rather than divide by it, so the fallback is a blank icon instead of a bad one.
            var bounds = geometry.Bounds;
            if (!bounds.IsEmpty && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) && Math.Max(bounds.Width, bounds.Height) > 0)
            {
                var scale = 14.0 / Math.Max(bounds.Width, bounds.Height);
                var tx = 8 - (bounds.X + bounds.Width / 2) * scale;
                if (geometryKey == "I.Play")
                    tx += bounds.Width / 6 * scale;
                var ty = 8 - (bounds.Y + bounds.Height / 2) * scale;
                group.Transform = new TransformGroup
                {
                    Children = { new ScaleTransform(scale, scale), new TranslateTransform(tx, ty) }
                };
            }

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
                if (TopBar.FocusSearch())
                    e.Handled = true;
                return;
            }

            // Let the caret have the arrow keys while typing (Escape still closes panels).
            if (Keyboard.FocusedElement is TextBox && e.Key != Key.Escape)
                return;

            if (e.Key == Key.OemQuestion && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                e.Handled = true;
                OpenShortcuts();
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (CloseTopPanel())
                    e.Handled = true;
                return;
            }

            if (ctrl)
            {
                if (e.IsRepeat)
                    return;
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

            // Left/Right seek 5 seconds anywhere outside a list, grid, combo box or focused
            // slider. Lists keep the arrows for row navigation; sliders use the same 5 s step.
            if (e.Key is Key.Left or Key.Right
                && Keyboard.FocusedElement is not (ListBoxItem or ListView or ListBox
                    or System.Windows.Controls.Primitives.RangeBase or System.Windows.Controls.ComboBox))
            {
                _vm.SeekBy(e.Key == Key.Right ? 5 : -5);
                e.Handled = true;
                return;
            }

            // Up/Down adjust volume anywhere outside a list, combo box or focused slider.
            if (e.Key is Key.Up or Key.Down
                && Keyboard.FocusedElement is not (ListBoxItem or ListView or ListBox
                    or System.Windows.Controls.Primitives.RangeBase or System.Windows.Controls.ComboBox))
            {
                _vm.Volume = Math.Clamp(_vm.Volume + (e.Key == Key.Up ? 0.05 : -0.05), 0, 1);
                e.Handled = true;
                return;
            }

            // Arrow keys and Enter belong to a list that has the focus.
            if (Keyboard.FocusedElement is ListBoxItem && e.Key is Key.Left or Key.Right or Key.Enter or Key.Up or Key.Down)
                return;

            // Focused buttons and sliders keep their navigation keys: Space activates
            // the button, arrows adjust the slider instead of seeking. The letter
            // shortcuts (M/S/R) still apply in that state.
            if (e.Key is Key.Space or Key.Enter
                    or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            {
                if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase
                    || Keyboard.FocusedElement is System.Windows.Controls.Primitives.RangeBase
                    || Keyboard.FocusedElement is System.Windows.Controls.ComboBox)
                    return;
            }

            // Toggles must fire once per press; only seeking and volume should autorepeat.
            if (e.IsRepeat && e.Key is Key.Space or Key.M or Key.F or Key.S or Key.R)
            {
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.Space:
                    _vm.TogglePlayPause();
                    e.Handled = true;
                    break;
                case Key.M:
                    _vm.ToggleMute();
                    e.Handled = true;
                    break;
                case Key.F:
                    _vm.ToggleCurrentFavoriteCommand.Execute(null);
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

            if (_vm.CurrentPage == Models.NavPage.NowPlaying)
            {
                _vm.ToggleNowPlayingCommand.Execute(null);
                return true;
            }

            if (_vm.IsDetailPanelOpen)
            {
                _vm.IsDetailPanelOpen = false;
                return true;
            }

            if (_vm.IsSearching)
            {
                _vm.SearchQuery = string.Empty;
                return true;
            }

            return false;
        }

        #endregion

        #region Dialogs

        private string? ShowTextPrompt(string title, string label, string defaultValue, string confirmText)
        {
            var dialog = new PromptDialog(title, label, defaultValue, confirmText: confirmText) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.ResponseText : null;
        }

        /// <summary>Opens the keyboard shortcut list, from the ? key or the info button in the top bar.</summary>
        public void OpenShortcuts()
        {
            var dialog = new ShortcutsDialog { Owner = this };
            dialog.ShowDialog();
        }

        #endregion
    }
}
