using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Needle.Models;

namespace Needle.Services
{
    /// <summary>One complete set of surface, text and accent colors for a theme and light/dark mode.</summary>
    public sealed class ThemePalette
    {
        public Color BgBase { get; init; }
        public Color BgSidebar { get; init; }
        public Color BgSurface { get; init; }
        public Color BgElevated { get; init; }
        public Color BgHover { get; init; }
        public Color BgActive { get; init; }
        public Color BorderHairline { get; init; }
        public Color TextPrimary { get; init; }
        public Color TextSecondary { get; init; }
        public Color TextTertiary { get; init; }
        public Color Accent { get; init; }
        public Color AccentHover { get; init; }
        public Color AccentSoft { get; init; }
        public Color Ink { get; init; }
        public Color Danger { get; init; }
        public Color Track { get; init; }
        public Color TileShade { get; init; }
        public Color StoryVeilSoft { get; init; }
        public Color StoryVeilSolid { get; init; }

        public Color AccentTransparent => Color.FromArgb(0, Accent.R, Accent.G, Accent.B);

        /// <summary>Color resources that make up a palette, keyed by the names in Themes/Palette.xaml.</summary>
        public IReadOnlyDictionary<string, Color> ToColorResources() => new Dictionary<string, Color>
        {
            ["BgBaseColor"] = BgBase,
            ["BgSidebarColor"] = BgSidebar,
            ["BgSurfaceColor"] = BgSurface,
            ["BgElevatedColor"] = BgElevated,
            ["BgHoverColor"] = BgHover,
            ["BgActiveColor"] = BgActive,
            ["BorderHairlineColor"] = BorderHairline,
            ["TextPrimaryColor"] = TextPrimary,
            ["TextSecondaryColor"] = TextSecondary,
            ["TextTertiaryColor"] = TextTertiary,
            ["AccentColor"] = Accent,
            ["AccentHoverColor"] = AccentHover,
            ["AccentSoftColor"] = AccentSoft,
            ["InkColor"] = Ink,
            ["DangerColor"] = Danger,
            ["TrackColor"] = Track,
            ["AccentTransparentColor"] = AccentTransparent,
            ["TileShadeColor"] = TileShade,
            ["StoryVeilSoftColor"] = StoryVeilSoft,
            ["StoryVeilSolidColor"] = StoryVeilSolid
        };
    }

    /// <summary>
    /// Applies a theme at runtime by replacing the color and brush entries in Palette.xaml.
    /// WPF freezes compiled resource brushes, so all palette references use DynamicResource
    /// and pick up the new brushes as soon as the dictionary changes.
    /// </summary>
    public static class ThemeService
    {
        private static readonly Dictionary<(AppTheme Theme, bool Light), ThemePalette> Palettes = BuildPalettes();
        private static readonly string[] BrushKeys =
        {
            "BgBase", "BgSidebar", "BgSurface", "BgElevated", "BgHover", "BgActive",
            "BorderHairline", "TextPrimary", "TextSecondary", "TextTertiary",
            "Accent", "AccentHover", "AccentSoft", "Ink", "DangerBrush", "TrackBrush", "TileShade"
        };

        public static event EventHandler? ThemeChanged;

        public static AppTheme Theme { get; private set; } = AppTheme.Classic;
        public static bool IsLightMode { get; private set; }
        public static ThemePalette CurrentPalette => GetPalette(Theme, IsLightMode);

        public static ThemePalette GetPalette(AppTheme theme, bool isLight)
            => Palettes.TryGetValue((Normalize(theme), isLight), out var palette)
                ? palette
                : Palettes[(AppTheme.Classic, false)];

        public static void Apply(AppTheme theme, bool isLight)
        {
            theme = Normalize(theme);
            if (theme == Theme && isLight == IsLightMode && _applied)
                return;

            Theme = theme;
            IsLightMode = isLight;
            var palette = CurrentPalette;
            var dictionary = Application.Current == null ? null : FindPalette(Application.Current.Resources);
            if (dictionary != null)
            {
                var colors = palette.ToColorResources();
                foreach (var (key, color) in colors)
                    dictionary[key] = color;
                foreach (var brushKey in BrushKeys)
                {
                    var colorKey = brushKey == "DangerBrush" ? "DangerColor"
                        : brushKey == "TrackBrush" ? "TrackColor"
                        : brushKey == "TileShade" ? "TileShadeColor"
                        : brushKey + "Color";
                    var brush = new SolidColorBrush(colors[colorKey]);
                    brush.Freeze();
                    dictionary[brushKey] = brush;
                }
            }
            _applied = dictionary != null;
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

        private static bool _applied;

        private static AppTheme Normalize(AppTheme theme)
            => Enum.IsDefined(typeof(AppTheme), theme) ? theme : AppTheme.Classic;

        private static ResourceDictionary? FindPalette(ResourceDictionary dictionary)
        {
            if (dictionary.Contains("BgBase") && dictionary.Contains("BgBaseColor"))
                return dictionary;
            foreach (var merged in dictionary.MergedDictionaries)
            {
                var found = FindPalette(merged);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;

        private static ThemePalette Dark(
            string bgBase, string bgSidebar, string bgSurface, string bgElevated,
            string bgHover, string bgActive, string border, string textPrimary,
            string textSecondary, string textTertiary, string accent, string accentHover,
            string accentSoft, string ink, string danger, string track) => new()
        {
            BgBase = C(bgBase),
            BgSidebar = C(bgSidebar),
            BgSurface = C(bgSurface),
            BgElevated = C(bgElevated),
            BgHover = C(bgHover),
            BgActive = C(bgActive),
            BorderHairline = C(border),
            TextPrimary = C(textPrimary),
            TextSecondary = C(textSecondary),
            TextTertiary = C(textTertiary),
            Accent = C(accent),
            AccentHover = C(accentHover),
            AccentSoft = C(accentSoft),
            Ink = C(ink),
            Danger = C(danger),
            Track = C(track),
            TileShade = C("#2E000000"),
            StoryVeilSoft = C("#F0141210"),
            StoryVeilSolid = C("#FF141210")
        };

        private static ThemePalette Light(
            string bgBase, string bgSidebar, string bgElevated, string bgHover,
            string bgActive, string border, string textPrimary, string textSecondary,
            string textTertiary, string accent, string accentHover, string accentSoft,
            string danger, string track) => new()
        {
            BgBase = C(bgBase),
            BgSidebar = C(bgSidebar),
            BgSurface = C("#FFFFFF"),
            BgElevated = C(bgElevated),
            BgHover = C(bgHover),
            BgActive = C(bgActive),
            BorderHairline = C(border),
            TextPrimary = C(textPrimary),
            TextSecondary = C(textSecondary),
            TextTertiary = C(textTertiary),
            Accent = C(accent),
            AccentHover = C(accentHover),
            AccentSoft = C(accentSoft),
            Ink = C("#FFFFFF"),
            Danger = C(danger),
            Track = C(track),
            TileShade = C("#1F000000"),
            StoryVeilSoft = C("#F0F9F6F2"),
            StoryVeilSolid = C("#FFF9F6F2")
        };

        private static Dictionary<(AppTheme, bool), ThemePalette> BuildPalettes() => new()
        {
            // Classic: the original warm charcoal and amber, unchanged in dark mode.
            [(AppTheme.Classic, false)] = Dark(
                "#131210", "#191714", "#1F1C18", "#272320", "#2E2924", "#362F28", "#2E2923",
                "#F3EEE5", "#B8AEA0", "#A09688", "#E6A23C", "#F2B85A", "#3A2C17",
                "#1A1408", "#EB7E6F", "#6D6458"),
            [(AppTheme.Classic, true)] = Light(
                "#F7F4EE", "#F1ECE3", "#F5F0E7", "#EAE2D5", "#E2D7C6", "#E3DACB",
                "#231C12", "#665B4C", "#7E7261", "#995407", "#7D4305", "#F7E5C8",
                "#C2382E", "#D6CBB9"),

            // Blue: deep midnight navy surfaces with a clear sky-blue accent.
            [(AppTheme.Blue, false)] = Dark(
                "#0D1424", "#121B2E", "#18243B", "#1F2E49", "#263854", "#2E4261", "#263552",
                "#EDF3FC", "#AEBED6", "#92A4C0", "#7AB3FF", "#9CC8FF", "#1C3358",
                "#091426", "#F08A8A", "#4C5C78"),
            [(AppTheme.Blue, true)] = Light(
                "#F3F7FD", "#E9F0FA", "#EEF4FC", "#DFEAF8", "#D2E1F5", "#D7E3F4",
                "#111E33", "#4B5E7A", "#657892", "#1E5CC0", "#1749A0", "#DCE9FB",
                "#C4323B", "#C5D5EA"),

            // Green: forest-toned charcoal with a soft sage/mint accent.
            [(AppTheme.Green, false)] = Dark(
                "#101713", "#151F1A", "#1B2821", "#233229", "#2A3C31", "#33483A", "#293A2F",
                "#EDF6EF", "#AFC4B5", "#94AC9A", "#83D49C", "#A3E4B7", "#1D3A28",
                "#0B1B11", "#F08A7E", "#4B6354"),
            [(AppTheme.Green, true)] = Light(
                "#F3F8F4", "#EAF3EC", "#EDF5EF", "#DDECE1", "#CEE3D5", "#D5E6D9",
                "#122117", "#4A6352", "#637C6B", "#1E7548", "#175E39", "#DAF0E2",
                "#C23830", "#C4DACB"),

            // Pink: deep aubergine/plum surfaces with an orchid rose accent.
            [(AppTheme.Pink, false)] = Dark(
                "#17111B", "#1E1624", "#261C2E", "#302338", "#3A2A44", "#463250", "#362740",
                "#FAF0F8", "#CCB6CB", "#B39BB4", "#F09AD4", "#F7B6E2", "#472847",
                "#210E1E", "#F38B93", "#6B5470"),
            [(AppTheme.Pink, true)] = Light(
                "#FAF4F9", "#F3EAF3", "#F7EEF6", "#EFE0EF", "#E7D2E7", "#EBDCEB",
                "#251327", "#6B4F6D", "#85698A", "#A63A83", "#8A2C6C", "#F6DDEE",
                "#C43149", "#DFC7DC")
        };
    }
}
