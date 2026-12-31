using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Needle.Models;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The full-window Now Playing view: artwork, title, artist, album and lyrics.</summary>
    public partial class NowPlayingView : UserControl
    {
        private MainViewModel? _vm;

        public NowPlayingView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) =>
            {
                ThemeService.ThemeChanged += OnThemeChanged;
                UpdateBackdrop(_vm?.CurrentArtwork);
            };
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
            UpdateBackdrop(null);
        }

        private void OnThemeChanged(object? sender, EventArgs e) => UpdateBackdrop(_vm?.CurrentArtwork);

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (_vm == null) return;
            var menu = AppMenus.CurrentTrackMenu(_vm);
            menu.PlacementTarget = MoreButton;
            menu.IsOpen = true;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null)
            {
                _vm.PropertyChanged -= OnViewModelPropertyChanged;
                _vm.ActiveLyricChanged -= OnActiveLyricChanged;
            }

            _vm = e.NewValue as MainViewModel;
            if (_vm != null)
            {
                _vm.PropertyChanged += OnViewModelPropertyChanged;
                _vm.ActiveLyricChanged += OnActiveLyricChanged;
                UpdateBackdrop(_vm.CurrentArtwork);
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentArtwork))
                UpdateBackdrop(_vm?.CurrentArtwork);
        }

        // The view is tinted with the average colour of the cover.
        private void UpdateBackdrop(BitmapSource? artwork)
        {
            var baseColor = (Color)FindResource("BgBaseColor");
            var tint = Blend(AverageColor(artwork), baseColor, 0.34);
            var brush = new LinearGradientBrush(tint, baseColor, new Point(0, 0), new Point(0.15, 1));
            brush.Freeze();
            NowPlayingBackdrop.Background = brush;
        }

        private static Color AverageColor(BitmapSource? bitmap)
        {
            var fallback = ThemeService.CurrentPalette.BgElevated;
            if (bitmap == null || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                return fallback;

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
                    ? fallback
                    : Color.FromRgb((byte)(r / weight), (byte)(g / weight), (byte)(b / weight));
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        private static Color Blend(Color color, Color toward, double amount)
            => Color.FromRgb(
                (byte)(color.R * amount + toward.R * (1 - amount)),
                (byte)(color.G * amount + toward.G * (1 - amount)),
                (byte)(color.B * amount + toward.B * (1 - amount)));

        #region Lyrics

        private static bool IsAncestorOf(DependencyObject ancestor, DependencyObject node)
        {
            while (System.Windows.Media.VisualTreeHelper.GetParent(node) is DependencyObject parent)
            {
                if (ReferenceEquals(parent, ancestor)) return true;
                node = parent;
            }
            return false;
        }

        private void OnActiveLyricChanged(object? sender, int index)
        {
            if (index < 0 || index >= LyricsList.Items.Count)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                LyricsList.UpdateLayout();
                if (LyricsList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement line)
                    return;
                if (!LyricsScroller.IsLoaded || !IsAncestorOf(LyricsScroller, line))
                    return;

                var top = line.TransformToVisual(LyricsScroller).Transform(new Point(0, 0)).Y + LyricsScroller.VerticalOffset;
                LyricsScroller.ScrollToVerticalOffset(top - LyricsScroller.ViewportHeight / 2 + line.ActualHeight / 2);
            }), DispatcherPriority.Background);
        }

        #endregion
    }
}
