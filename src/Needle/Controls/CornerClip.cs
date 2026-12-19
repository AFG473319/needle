using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Needle.Controls
{
    /// <summary>
    /// Clips a Border to its corner radius, so an Image inside it gets rounded corners.
    /// </summary>
    public static class CornerClip
    {
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(CornerClip),
            new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Border border)
                return;

            if ((bool)e.NewValue)
            {
                border.Loaded += OnLoaded;
                border.SizeChanged += OnSizeChanged;
            }
            else
            {
                border.Loaded -= OnLoaded;
                border.SizeChanged -= OnSizeChanged;
                border.Clip = null;
            }
        }

        private static void OnLoaded(object sender, RoutedEventArgs e) => Apply((Border)sender);

        private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Apply((Border)sender);


        private static void Apply(Border border)
        {
            if (border.ActualWidth <= 0 || border.ActualHeight <= 0)
                return;

            var r = border.CornerRadius;
            var radius = Math.Min(Math.Min(r.TopLeft, r.TopRight), Math.Min(r.BottomLeft, r.BottomRight));
            border.Clip = new RectangleGeometry(new Rect(0, 0, border.ActualWidth, border.ActualHeight), radius, radius);
        }
    }
}
