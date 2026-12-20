using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Needle.Views
{
    /// <summary>
    /// Paints a standard-chrome window's title bar in the app's colors via DWM, so dialogs
    /// never show the light system caption. Borderless windows don't need this.
    /// </summary>
    public static class DarkTitleBar
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaCaptionColor = 35;
        private const int DwmwaTextColor = 36;

        // Palette BgSurface #1F1C18 and TextPrimary #F3EEE5 as COLORREF (0x00BBGGRR).
        private const int CaptionColor = 0x00181C1F;
        private const int TextColor = 0x00E5EEF3;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Apply(Window window)
        {
            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero)
                    return;
                var dark = 1;
                if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
                var caption = CaptionColor;
                DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
                var text = TextColor;
                DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
            };
        }
    }
}
