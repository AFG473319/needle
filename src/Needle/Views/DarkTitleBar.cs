using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>
    /// Paints a standard-chrome window's title bar in the app's current palette via DWM, so
    /// dialogs never show a mismatched system caption. Borderless windows don't need this.
    /// </summary>
    public static class DarkTitleBar
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaCaptionColor = 35;
        private const int DwmwaTextColor = 36;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Apply(Window window)
        {
            EventHandler? onThemeChanged = null;
            window.SourceInitialized += (_, _) =>
            {
                ApplyToHandle(new WindowInteropHelper(window).Handle);
                onThemeChanged = (_, _) => ApplyToHandle(new WindowInteropHelper(window).Handle);
                ThemeService.ThemeChanged += onThemeChanged;
            };
            window.Closed += (_, _) =>
            {
                if (onThemeChanged != null)
                    ThemeService.ThemeChanged -= onThemeChanged;
            };
        }

        public static void ApplyToHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            var palette = ThemeService.CurrentPalette;
            var dark = ThemeService.IsLightMode ? 0 : 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
            var caption = ToColorRef(palette.BgSurface);
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
            var text = ToColorRef(palette.TextPrimary);
            DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
        }

        // COLORREF is 0x00BBGGRR.
        private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);
    }
}
