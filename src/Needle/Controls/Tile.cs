using System.Windows;

namespace Needle.Controls
{
    /// <summary>Marks the tile under the mouse, so the parts inside a tile template can react to hovering.</summary>
    public static class Tile
    {
        public static readonly DependencyProperty IsHotProperty = DependencyProperty.RegisterAttached(
            "IsHot",
            typeof(bool),
            typeof(Tile),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetIsHot(DependencyObject element) => (bool)element.GetValue(IsHotProperty);

        public static void SetIsHot(DependencyObject element, bool value) => element.SetValue(IsHotProperty, value);
    }
}
