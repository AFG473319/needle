using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Needle.Controls
{
    /// <summary>
    /// Stroke-drawn line icon. The geometry lives on a 24x24 grid and is scaled
    /// uniformly to the control size, so the stroke weight scales with it.
    /// </summary>
    public sealed class Icon : Control
    {
        public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
            nameof(Data),
            typeof(Geometry),
            typeof(Icon),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(
            nameof(Filled),
            typeof(bool),
            typeof(Icon),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            nameof(StrokeThickness),
            typeof(double),
            typeof(Icon),
            new FrameworkPropertyMetadata(1.7, FrameworkPropertyMetadataOptions.AffectsRender));

        public Geometry? Data
        {
            get => (Geometry?)GetValue(DataProperty);
            set => SetValue(DataProperty, value);
        }

        /// <summary>Fills the shape with the foreground brush in addition to stroking it.</summary>
        public bool Filled
        {
            get => (bool)GetValue(FilledProperty);
            set => SetValue(FilledProperty, value);
        }

        /// <summary>Stroke width in 24-grid units.</summary>
        public double StrokeThickness
        {
            get => (double)GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        static Icon()
        {
            FocusableProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
        }

        public Icon()
        {
            IsHitTestVisible = false;
        }
    }

    /// <summary>
    /// Lets any button ask for a filled glyph without owning an Icon:
    /// c:IconState.Filled="True". The button templates read it from their templated parent.
    /// </summary>
    public static class IconState
    {
        public static readonly DependencyProperty FilledProperty = DependencyProperty.RegisterAttached(
            "Filled",
            typeof(bool),
            typeof(IconState),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static bool GetFilled(DependencyObject element) => (bool)element.GetValue(FilledProperty);

        public static void SetFilled(DependencyObject element, bool value) => element.SetValue(FilledProperty, value);
    }
}
