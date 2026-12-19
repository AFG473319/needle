using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Needle.Controls
{
    /// <summary>
    /// Three small bars that dance while a track is playing, drawn in the ambient foreground.
    /// </summary>
    public sealed class EqualizerBars : Control
    {
        public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(EqualizerBars),
            new FrameworkPropertyMetadata(false, OnIsPlayingChanged));

        private ScaleTransform? _bar1;
        private ScaleTransform? _bar2;
        private ScaleTransform? _bar3;
        private bool _playing;

        public bool IsPlaying
        {
            get => (bool)GetValue(IsPlayingProperty);
            set => SetValue(IsPlayingProperty, value);
        }

        static EqualizerBars()
        {
            FocusableProperty.OverrideMetadata(typeof(EqualizerBars), new FrameworkPropertyMetadata(false));
        }

        public EqualizerBars()
        {
            IsHitTestVisible = false;
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            // Transforms declared inside a template arrive frozen, so each bar gets its own.
            _bar1 = OwnTransform(GetTemplateChild("Bar1") as FrameworkElement);
            _bar2 = OwnTransform(GetTemplateChild("Bar2") as FrameworkElement);
            _bar3 = OwnTransform(GetTemplateChild("Bar3") as FrameworkElement);

            if (_playing)
                Start();
            else
                Stop();
        }

        private static void OnIsPlayingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var bars = (EqualizerBars)d;
            bars._playing = (bool)e.NewValue;
            if (bars._bar1 == null)
                return;

            if (bars._playing)
                bars.Start();
            else
                bars.Stop();
        }

        private void Start()
        {
            Animate(_bar1, 420, 0.25);
            Animate(_bar2, 560, 0.4);
            Animate(_bar3, 480, 0.15);
        }

        private void Stop()
        {
            Rest(_bar1, 0.35);
            Rest(_bar2, 0.7);
            Rest(_bar3, 0.5);
        }

        private static ScaleTransform? OwnTransform(FrameworkElement? bar)
        {
            if (bar == null)
                return null;

            var transform = new ScaleTransform(1, 1);
            bar.RenderTransform = transform;
            return transform;
        }

        private static void Animate(ScaleTransform? bar, int millis, double from)
        {
            if (bar == null)
                return;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            bar.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                new DoubleAnimation(from, 1.0, TimeSpan.FromMilliseconds(millis))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = ease
                });
        }

        private static void Rest(ScaleTransform? bar, double scaleY)
        {
            if (bar == null)
                return;
            bar.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            bar.ScaleY = scaleY;
        }
    }
}
