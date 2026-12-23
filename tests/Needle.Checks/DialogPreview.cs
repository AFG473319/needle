using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Needle.Services;
using Needle.Views;

namespace Needle.Checks
{
    /// <summary>
    /// Optional offline layout check and screenshot export for the metadata dialogs.
    /// Never shows a window, never acquires the app mutex, and never makes a network request.
    /// Run with: Needle.Checks --render-dialogs &lt;output-folder&gt;
    /// </summary>
    internal static class DialogPreview
    {
        public static int Render(string outputDirectory)
        {
            Directory.CreateDirectory(outputDirectory);
            var failures = 0;

            void Check(bool condition, string label)
            {
                Console.WriteLine($"{(condition ? "PASS" : "FAIL")}: {label}");
                if (!condition) failures++;
            }

            var app = new Needle.App();
            app.InitializeComponent();

            using var service = new OnlineMetadataService(Path.Combine(outputDirectory, "preview-covers"));

            var cleanEdit = new EditDialog("Edit info", "Glass Harbour", "Harbor Lights", "Unknown Album");
            CheckOverlapsDoNotHappen(cleanEdit, Check, "edit dialog buttons");
            SaveContent(cleanEdit, Path.Combine(outputDirectory, "edit-clean.png"));
            cleanEdit.Close();

            var dirtyEdit = new EditDialog("Edit info", "Little Mix - Black Magic [MkElfR_NPBI]", "Little Mix", "Unknown Album");
            Check(dirtyEdit.SongTitle == "Black Magic" && dirtyEdit.Artist == "Little Mix",
                "edit dialog prefills clean title and artist from a messy download name");
            CheckOverlapsDoNotHappen(dirtyEdit, Check, "dirty edit dialog buttons");
            SaveContent(dirtyEdit, Path.Combine(outputDirectory, "edit-dirty.png"));

            dirtyEdit.ApplyLookup("Little Mix", "Get Weird (Deluxe Edition)", "Black Magic");
            Check(dirtyEdit.SongTitle == "Black Magic" && dirtyEdit.Album == "Get Weird (Deluxe Edition)",
                "confirming an online release fills title and album in edit dialog");
            dirtyEdit.Close();

            foreach (var (name, song, artist) in new[]
            {
                ("lookup.png", "Glass Harbour", "Harbor Lights"),
                ("lookup-dirty.png", "Little Mix - Black Magic [MkElfR_NPBI]", "Little Mix")
            })
            {
                var lookup = new OnlineLookupWindow(song, artist, "Unknown Album", service, wantCover: false)
                {
                    Width = 920,
                    Height = 720
                };
                var releases = SampleReleases();
                var tracks = Enumerable.Range(1, 16).Select(i => new OnlineTrack
                {
                    Number = i,
                    Title = i == 1 ? "Black Magic" : $"Song Number {i} (With a Slightly Longer Title)",
                    LengthMs = 205000 + i * 3123
                }).ToList();
                lookup.SetOfflineTracksForCheck(tracks);
                lookup.ShowResults(releases, selectFirst: true);
                lookup.UpdateLayout();

                if (name == "lookup-dirty.png")
                {
                    Check(GetTextBoxText(lookup, "FieldBox") == "Black Magic" && GetTextBoxText(lookup, "ArtistBox") == "Little Mix",
                        "online lookup prefills clean song and singer boxes");
                }

                SaveContent(lookup, Path.Combine(outputDirectory, name), fixedClientHeight: 681);
                var listBox = FindByName<ListBox>((DependencyObject)lookup.Content, "Releases");
                var trackBox = FindByName<ListBox>((DependencyObject)lookup.Content, "TrackList");
                var confirm = FindByName<Button>((DependencyObject)lookup.Content, "ConfirmButton");
                var root = (FrameworkElement)lookup.Content;
                Check(listBox != null && listBox.ActualHeight >= 300, $"releases list has room to browse ({listBox?.ActualHeight:F0}px)");
                Check(trackBox != null && trackBox.ActualHeight >= 200, $"track list has room to browse ({trackBox?.ActualHeight:F0}px)");
                if (trackBox != null && confirm != null)
                    Check(RectOf(trackBox, root).Bottom <= RectOf(confirm, root).Top + 1,
                        "track list never overlaps footer buttons");
                lookup.Close();
            }

            Console.WriteLine(failures == 0 ? "DIALOG CHECKS PASSED" : $"{failures} DIALOG CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        private static void CheckOverlapsDoNotHappen(EditDialog dialog, Action<bool, string> check, string label)
        {
            var root = (FrameworkElement)dialog.Content;
            root.Measure(new Size(520, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, 520, root.DesiredSize.Height));
            root.UpdateLayout();

            var buttons = Descendants(root).OfType<Button>()
                .Where(b => b.Content is string s && new[] { "Reset to original", "Look up online", "Cancel", "Save" }.Contains(s))
                .ToList();
            check(buttons.Count == 4, $"{label}: all four buttons found");
            if (buttons.Count != 4) return;

            Rect Box(string content)
            {
                var b = buttons.First(x => Equals(x.Content, content));
                var p = b.TransformToVisual(root).Transform(new Point(0, 0));
                return new Rect(p.X, p.Y, b.ActualWidth, b.ActualHeight);
            }

            var reset = Box("Reset to original");
            var online = Box("Look up online");
            var cancel = Box("Cancel");
            var save = Box("Save");
            check(reset.Right <= online.Left && online.Right <= cancel.Left && cancel.Right <= save.Left,
                $"{label}: Reset, Look up online, Cancel and Save do not overlap ({reset.Right:F0}/{online.Left:F0}, {online.Right:F0}/{cancel.Left:F0}, {cancel.Right:F0}/{save.Left:F0})");
            check(save.Right <= root.ActualWidth, $"{label}: Save button fits inside window");
        }

        private static string GetTextBoxText(Window window, string name)
            => FindByName<TextBox>((DependencyObject)window.Content, name)?.Text ?? string.Empty;

        private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement
            => Descendants(root).OfType<T>().FirstOrDefault(e => e.Name == name);

        private static Rect RectOf(FrameworkElement element, Visual relativeTo)
        {
            var p = element.TransformToVisual(relativeTo).Transform(new Point(0, 0));
            return new Rect(p.X, p.Y, element.ActualWidth, element.ActualHeight);
        }

        private static void SaveContent(Window window, string path, double? fixedClientHeight = null)
        {
            var root = (FrameworkElement)window.Content;
            TextElement.SetForeground(root, window.Foreground);
            TextElement.SetFontFamily(root, window.FontFamily);
            TextElement.SetFontSize(root, window.FontSize);
            TextOptions.SetTextFormattingMode(root, TextOptions.GetTextFormattingMode(window));

            var width = window.Width;
            var height = fixedClientHeight ?? double.PositiveInfinity;
            root.Measure(new Size(width, height));
            if (double.IsInfinity(height)) height = root.DesiredSize.Height;
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                var brush = new VisualBrush(root)
                {
                    Viewbox = new Rect(0, 0, width, height),
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.None
                };
                dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
            }

            var bitmap = new RenderTargetBitmap((int)(width * 2), (int)(height * 2), 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var nested in Descendants(child))
                    yield return nested;
            }
        }

        private static List<OnlineRelease> SampleReleases() => new()
        {
            new OnlineRelease { Id = "itunes:1", Title = "Get Weird (Deluxe Edition)", Artist = "Little Mix", Date = "2015-11-06", Kind = "Album", TrackCount = 16, TrackNumber = 1, SameArtist = true, Source = "iTunes" },
            new OnlineRelease { Id = "itunes:2", Title = "Get Weird (The Expanded Edition)", Artist = "Little Mix", Date = "2016-11-18", Kind = "Album", TrackCount = 22, TrackNumber = 1, SameArtist = true, Source = "iTunes" },
            new OnlineRelease { Id = "itunes:3", Title = "Black Magic - Single", Artist = "Little Mix", Date = "2015-05-29", Kind = "Single", TrackCount = 3, TrackNumber = 1, SameArtist = true, Source = "iTunes" },
            new OnlineRelease { Id = "itunes:4", Title = "Between Us (The Fxperience)", Artist = "Little Mix", Date = "2018-11-16", Kind = "Album", TrackCount = 18, TrackNumber = 5, SameArtist = true, SameTake = false, Source = "iTunes" },
            new OnlineRelease { Id = "itunes:5", Title = "Salute (Deluxe Edition)", Artist = "Little Mix", Date = "2013-09-16", Kind = "Album", TrackCount = 16, TrackNumber = 0, SameArtist = true, SameTake = false, Source = "iTunes" },
            new OnlineRelease { Id = "itunes:6", Title = "Now That's What I Call Music! 90", Artist = "Various Artists", Date = "2015-07-24", Kind = "Album · Compilation", TrackCount = 44, TrackNumber = 9, SameArtist = false, Source = "iTunes" }
        };
    }
}
