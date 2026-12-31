using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Needle.Controls
{
    /// <summary>
    /// A seek/volume slider drawn directly, behaving like the ones in other players:
    /// the thumb appears anywhere in the control's bounds, clicking jumps to the point,
    /// dragging keeps working outside the control (mouse capture), and the fill always
    /// ends exactly at the thumb's centre. Replaces the templated Slider, whose Track
    /// repeat-buttons and thumb travel offset made hover, fill and click-to-seek fight
    /// each other.
    /// </summary>
    public class MediaSlider : RangeBase
    {
        public static readonly RoutedEvent DragStartedEvent =
            EventManager.RegisterRoutedEvent(nameof(DragStarted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MediaSlider));

        public static readonly RoutedEvent DragCompletedEvent =
            EventManager.RegisterRoutedEvent(nameof(DragCompleted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MediaSlider));

        /// <summary>Raised when a drag starts, before the value jumps to the pressed point.</summary>
        public event RoutedEventHandler DragStarted
        {
            add => AddHandler(DragStartedEvent, value);
            remove => RemoveHandler(DragStartedEvent, value);
        }

        /// <summary>Raised when a drag ends, after the last value from the pointer position.</summary>
        public event RoutedEventHandler DragCompleted
        {
            add => AddHandler(DragCompletedEvent, value);
            remove => RemoveHandler(DragCompletedEvent, value);
        }

        private const double TrackHeight = 4;
        private const double ThumbRadius = 6;
        // How far the thumb centre stops from each edge, so the circle never overhangs.
        private const double TravelMargin = ThumbRadius + 1;

        private Brush _trackBrush = Brushes.Transparent;
        private Brush _fillBrush = Brushes.Transparent;
        private Brush _thumbBrush = Brushes.Transparent;
        private bool _dragging;

        public MediaSlider()
        {
            Focusable = true;
            FocusVisualStyle = null;
            SnapsToDevicePixels = true;
            Cursor = Cursors.Hand;
            Background = Brushes.Transparent;
            RefreshPaletteBrushes();
            Unloaded += (_, _) => Needle.Services.ThemeService.ThemeChanged -= OnThemeChanged;
            Loaded += (_, _) =>
            {
                RefreshPaletteBrushes();
                Needle.Services.ThemeService.ThemeChanged -= OnThemeChanged;
                Needle.Services.ThemeService.ThemeChanged += OnThemeChanged;
            };
        }

        private void OnThemeChanged(object? sender, EventArgs e)
        {
            RefreshPaletteBrushes();
            InvalidateVisual();
        }

        private void RefreshPaletteBrushes()
        {
            var palette = Needle.Services.ThemeService.CurrentPalette;
            _trackBrush = TryFindResource("TrackBrush") as Brush ?? new SolidColorBrush(palette.Track);
            _fillBrush = TryFindResource("Accent") as Brush ?? new SolidColorBrush(palette.Accent);
            _thumbBrush = TryFindResource("TextPrimary") as Brush ?? new SolidColorBrush(palette.TextPrimary);
        }

        protected override void OnValueChanged(double oldValue, double newValue) => InvalidateVisual();

        protected override void OnMinimumChanged(double oldMinimum, double newMinimum) => InvalidateVisual();

        protected override void OnMaximumChanged(double oldMaximum, double newMaximum) => InvalidateVisual();

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

        protected override void OnMouseEnter(MouseEventArgs e) => InvalidateVisual();

        protected override void OnMouseLeave(MouseEventArgs e) => InvalidateVisual();

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!IsEnabled)
                return;
            Focus();
            CaptureMouse();
            BeginDrag();
            SetValueFromPoint(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
                SetValueFromPoint(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging)
                return;
            SetValueFromPoint(e.GetPosition(this));
            EndDrag();
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            // Capture lost without a button-up (Alt-Tab, etc.): finish the drag cleanly.
            EndDrag();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!IsEnabled || Maximum <= Minimum)
                return;
            var step = (Maximum - Minimum) / 20.0 * Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta) / 120);
            BeginDrag();
            Value = Math.Clamp(Value + step, Minimum, Maximum);
            EndDrag();
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            double? target = e.Key switch
            {
                Key.Left or Key.Down => Value - SmallChange,
                Key.Right or Key.Up => Value + SmallChange,
                Key.PageDown => Value - LargeChange,
                Key.PageUp => Value + LargeChange,
                Key.Home => Minimum,
                Key.End => Maximum,
                _ => null,
            };
            if (target == null || !IsEnabled)
                return;
            BeginDrag();
            Value = Math.Clamp(target.Value, Minimum, Maximum);
            EndDrag();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
                return;

            // Full-bounds transparent fill so the whole height is hoverable/clickable.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

            if (!IsEnabled)
                dc.PushOpacity(0.45);

            var cy = height / 2;
            var fraction = 0.0;
            if (double.IsFinite(Minimum) && double.IsFinite(Maximum) && double.IsFinite(Value) && Maximum > Minimum)
                fraction = Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1);
            var centreX = TravelMargin + fraction * Math.Max(0, width - 2 * TravelMargin);

            DrawCapsule(dc, _trackBrush, 0, cy - TrackHeight / 2, width, TrackHeight);
            if (centreX > 0)
                DrawCapsule(dc, _fillBrush, 0, cy - TrackHeight / 2, centreX, TrackHeight);

            if (IsMouseOver || _dragging || IsKeyboardFocused)
                dc.DrawEllipse(_thumbBrush, null, new Point(centreX, cy), ThumbRadius, ThumbRadius);

            if (!IsEnabled)
                dc.Pop();
        }

        private static void DrawCapsule(DrawingContext dc, Brush brush, double x, double y, double w, double h)
        {
            if (w <= 0)
                return;
            var r = h / 2;
            if (w <= h)
            {
                dc.DrawEllipse(brush, null, new Point(x + w / 2, y + r), r, r);
                return;
            }
            dc.DrawRectangle(brush, null, new Rect(x + r, y, w - 2 * r, h));
            dc.DrawEllipse(brush, null, new Point(x + r, y + r), r, r);
            dc.DrawEllipse(brush, null, new Point(x + w - r, y + r), r, r);
        }

        private void SetValueFromPoint(Point point)
        {
            var usable = ActualWidth - 2 * TravelMargin;
            if (!double.IsFinite(usable) || usable <= 0 || !double.IsFinite(point.X)
                || !double.IsFinite(Minimum) || !double.IsFinite(Maximum) || Maximum <= Minimum)
                return;
            var fraction = Math.Clamp((point.X - TravelMargin) / usable, 0, 1);
            Value = Minimum + fraction * (Maximum - Minimum);
        }

        private void BeginDrag()
        {
            if (_dragging)
                return;
            _dragging = true;
            RaiseEvent(new RoutedEventArgs(DragStartedEvent, this));
            InvalidateVisual();
        }

        private void EndDrag()
        {
            if (!_dragging)
                return;
            _dragging = false;
            RaiseEvent(new RoutedEventArgs(DragCompletedEvent, this));
            InvalidateVisual();
        }
    }
}
