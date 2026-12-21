using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Needle.Models;

namespace Needle.Services
{
    public static class WrappedExportService
    {
        public static void ExportToPng(WrappedReport report, string outputPath)
        {
            const int width = 960;
            const int height = 1080;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var bgBrush = new LinearGradientBrush(
                    Color.FromRgb(18, 19, 25),
                    Color.FromRgb(11, 12, 16),
                    90);
                dc.DrawRectangle(bgBrush, null, new Rect(0, 0, width, height));

                var accent = new SolidColorBrush(Color.FromRgb(124, 156, 255));
                var accentGlow = new RadialGradientBrush(
                    Color.FromArgb(42, 124, 156, 255),
                    Color.FromArgb(0, 124, 156, 255));
                dc.DrawEllipse(accentGlow, null, new Point(width - 140, 120), 280, 220);

                var textPrimary = new SolidColorBrush(Color.FromRgb(242, 243, 247));
                var textMuted = new SolidColorBrush(Color.FromRgb(148, 153, 168));
                var cardBrush = new SolidColorBrush(Color.FromRgb(26, 28, 36));
                var barTrack = new SolidColorBrush(Color.FromRgb(42, 45, 58));

                var font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var fontSemi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                var fontBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

                // Header
                DrawText(dc, "NEEDLE WRAPPED", 64, 56, 15, fontBold, accent);
                DrawText(dc, report.PeriodLabel, 64, 84, 48, fontBold, textPrimary);

                // Stat cards
                double cardY = 178;
                double cardW = (width - 128 - 32) / 3.0;
                DrawStatCard(dc, 64, cardY, cardW, 118, "LISTENING TIME", report.TotalTimeFormatted, cardBrush, fontBold, textPrimary, textMuted);
                DrawStatCard(dc, 64 + cardW + 16, cardY, cardW, 118, "TOTAL PLAYS", report.TotalPlays.ToString(CultureInfo.InvariantCulture), cardBrush, fontBold, textPrimary, textMuted);
                DrawStatCard(dc, 64 + (cardW + 16) * 2, cardY, cardW, 118, "LONGEST STREAK", report.StreakLabel, cardBrush, fontBold, textPrimary, textMuted);

                // Peak pills
                double metaY = 324;
                DrawText(dc, $"Peak hour: {report.TopHourLabel}   ·   Top day: {report.TopDayLabel}", 64, metaY, 17, fontSemi, textMuted);

                // Top tracks
                DrawSection(dc, "Top Tracks", report.TopTracks, 64, 376, width - 128, cardBrush, barTrack, accent, fontBold, fontSemi, font, textPrimary, textMuted);

                // Top artists + albums side by side
                double colW = (width - 128 - 28) / 2.0;
                DrawSection(dc, "Top Artists", report.TopArtists, 64, 704, colW, cardBrush, barTrack, accent, fontBold, fontSemi, font, textPrimary, textMuted);
                DrawSection(dc, "Top Albums", report.TopAlbums, 64 + colW + 28, 704, colW, cardBrush, barTrack, accent, fontBold, fontSemi, font, textPrimary, textMuted);

                // Footer
                DrawText(dc, "Generated locally by Needle · 100% offline", 64, height - 52, 13, font, textMuted);
            }

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));

            var tempPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write))
                {
                    encoder.Save(fs);
                }
                File.Move(tempPath, outputPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        private static void DrawStatCard(
            DrawingContext dc,
            double x, double y, double w, double h,
            string label, string value,
            Brush cardBrush, Typeface fontBold, Brush textPrimary, Brush textMuted)
        {
            dc.DrawRoundedRectangle(cardBrush, null, new Rect(x, y, w, h), 14, 14);
            DrawText(dc, label, x + 22, y + 24, 12, fontBold, textMuted);
            DrawText(dc, value, x + 22, y + 52, 32, fontBold, textPrimary);
        }

        private static void DrawSection(
            DrawingContext dc,
            string title,
            List<RankedItem> items,
            double x, double y, double width,
            Brush cardBrush, Brush barTrack, Brush accent,
            Typeface fontBold, Typeface fontSemi, Typeface font,
            Brush textPrimary, Brush textMuted)
        {
            DrawText(dc, title, x, y, 20, fontBold, textPrimary);
            double cardTop = y + 36;
            double cardHeight = 276;
            dc.DrawRoundedRectangle(cardBrush, null, new Rect(x, cardTop, width, cardHeight), 14, 14);

            double rowY = cardTop + 22;
            for (int i = 0; i < Math.Min(5, items.Count); i++)
            {
                var item = items[i];
                DrawText(dc, $"{item.Rank}.", x + 20, rowY, 15, fontBold, accent);
                var titleText = Truncate(item.Title, width > 500 ? 44 : 22);
                DrawText(dc, titleText, x + 48, rowY, 15, fontSemi, textPrimary);

                var stat = width > 500 ? $"{item.PlayCountText} · {item.DurationText}" : item.DurationText;
                var statFormatted = CreateFormattedText(stat, 13, font, textMuted);
                dc.DrawText(statFormatted, new Point(x + width - 20 - statFormatted.Width, rowY + 2));

                double barY = rowY + 27;
                double barWidth = width - 68;
                dc.DrawRoundedRectangle(barTrack, null, new Rect(x + 48, barY, barWidth, 5), 3, 3);
                var fraction = double.IsFinite(item.BarFraction) ? Math.Clamp(item.BarFraction, 0.05, 1.0) : 0.05;
                double fill = fraction * barWidth;
                dc.DrawRoundedRectangle(accent, null, new Rect(x + 48, barY, fill, 5), 3, 3);

                rowY += 50;
            }
        }

        private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Typeface typeface, Brush brush)
        {
            var ft = CreateFormattedText(text, size, typeface, brush);
            dc.DrawText(ft, new Point(x, y));
        }

        private static FormattedText CreateFormattedText(string text, double size, Typeface typeface, Brush brush)
        {
            return new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                size,
                brush,
                1.0);
        }

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen) return value;
            var length = Math.Max(1, maxLen - 1);
            // Never cut between the halves of a surrogate pair (emoji, some CJK names).
            if (char.IsHighSurrogate(value[length - 1]) && length < value.Length && char.IsLowSurrogate(value[length]))
                length--;
            return value[..length] + "…";
        }
    }
}
