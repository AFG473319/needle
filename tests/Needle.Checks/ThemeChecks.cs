using System;
using System.IO;
using System.Windows.Media;
using Needle.Models;
using Needle.Services;

namespace Needle.Checks
{
    internal static partial class Program
    {
        private static double RelativeLuminance(Color c)
        {
            static double Channel(byte b)
            {
                var s = b / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        private static double Contrast(Color a, Color b)
        {
            var light = Math.Max(RelativeLuminance(a), RelativeLuminance(b));
            var dark = Math.Min(RelativeLuminance(a), RelativeLuminance(b));
            return (light + 0.05) / (dark + 0.05);
        }

        private static void ThemeChecks(string tempRoot)
        {
            var themes = new[] { AppTheme.Classic, AppTheme.Blue, AppTheme.Green, AppTheme.Pink };
            var allDistinct = true;
            var allContrasts = true;
            var allTokens = true;

            foreach (var theme in themes)
            {
                foreach (var light in new[] { false, true })
                {
                    var p = ThemeService.GetPalette(theme, light);
                    var resources = p.ToColorResources();
                    if (resources.Count != 20 || resources.ContainsKey("InkColor") == false
                        || p.AccentTransparent.A != 0 || p.AccentTransparent.R != p.Accent.R
                        || p.AccentTransparent.G != p.Accent.G || p.AccentTransparent.B != p.Accent.B)
                        allTokens = false;

                    var pairs = new[]
                    {
                        (p.TextPrimary, p.BgBase),
                        (p.TextSecondary, p.BgBase),
                        (p.TextTertiary, p.BgSurface),
                        (p.Accent, p.BgBase),
                        (p.Accent, p.BgSurface),
                        (p.Accent, p.AccentSoft),
                        (p.Ink, p.Accent),
                        (p.Danger, p.BgSurface)
                    };
                    foreach (var (fg, bg) in pairs)
                        if (Contrast(fg, bg) < 4.5)
                            allContrasts = false;
                }
            }

            Check(allTokens, "all eight palettes expose every color token with a transparent accent");
            Check(allContrasts, "text, accent and danger colors meet 4.5:1 contrast in every theme and mode");

            var classicDark = ThemeService.GetPalette(AppTheme.Classic, false);
            Check(classicDark.BgBase.ToString() == "#FF131210"
                  && classicDark.Accent.ToString() == "#FFE6A23C"
                  && classicDark.TextPrimary.ToString() == "#FFF3EEE5",
                "classic dark keeps the original charcoal and amber palette");

            var navyDark = ThemeService.GetPalette(AppTheme.Blue, false);
            Check(navyDark.BgBase != classicDark.BgBase
                  && navyDark.BgBase.B > navyDark.BgBase.G && navyDark.BgBase.G > navyDark.BgBase.R
                  && navyDark.BgSurface.B > navyDark.BgSurface.R + 15
                  && navyDark.Accent.B > navyDark.Accent.R + 40,
                "blue dark uses navy surfaces and a blue accent");

            var darkAccents = new System.Collections.Generic.HashSet<Color>();
            var lightAccents = new System.Collections.Generic.HashSet<Color>();
            foreach (var theme in themes)
            {
                darkAccents.Add(ThemeService.GetPalette(theme, false).Accent);
                lightAccents.Add(ThemeService.GetPalette(theme, true).Accent);
                if (ThemeService.GetPalette(theme, false).BgSurface == ThemeService.GetPalette(theme, true).BgSurface)
                    allDistinct = false;
            }
            Check(darkAccents.Count == 4 && lightAccents.Count == 4 && allDistinct,
                "each theme has a distinct accent and distinct light/dark surfaces");

            var app = new System.Windows.Application();
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Needle;component/Themes/Palette.xaml", UriKind.Absolute)
            });
            var originalBrush = app.TryFindResource("BgBase") as SolidColorBrush;
            ThemeService.Apply(AppTheme.Pink, true);
            var updatedBrush = app.TryFindResource("BgBase") as SolidColorBrush;
            Check(originalBrush != null && updatedBrush != null && !ReferenceEquals(originalBrush, updatedBrush)
                  && updatedBrush.Color == ThemeService.GetPalette(AppTheme.Pink, true).BgBase
                  && app.TryFindResource("BgBaseColor") is Color color && color == ThemeService.GetPalette(AppTheme.Pink, true).BgBase,
                "applying a theme replaces the palette brushes and colors for DynamicResource consumers");
            ThemeService.Apply(AppTheme.Classic, false);

            var dbPath = Path.Combine(tempRoot, "theme-settings.db");
            var db = new DatabaseService(dbPath);
            db.SaveSettings(new AppSettings { Theme = AppTheme.Pink, IsLightMode = true });
            var loaded = new DatabaseService(dbPath).LoadSettings();
            Check(loaded.Theme == AppTheme.Pink && loaded.IsLightMode,
                "theme and light mode persist in SQLite");

            Execute(dbPath, "INSERT INTO settings(key,value) VALUES('theme','99') ON CONFLICT(key) DO UPDATE SET value=excluded.value;");
            Check(new DatabaseService(dbPath).LoadSettings().Theme == AppTheme.Classic,
                "an unknown stored theme falls back to Classic");
        }
    }
}
