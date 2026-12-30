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

            Check(DownloadPageLoadsCleanly(), "DownloadPage XAML loads with cover thumbnail template");
            CookiesDialog? fitCheck = null;
            Check(PageLoads(() => fitCheck = new CookiesDialog()), "CookiesDialog XAML loads cleanly");
            Check(fitCheck != null && fitCheck.MaxHeight <= SystemParameters.WorkArea.Height - 40,
                "cookies dialog caps its height to the screen work area");
            Check(PageLoads(() => new ApplyProgressWindow("Writing to files", "Copying tags and covers.", 120)),
                "ApplyProgressWindow XAML loads cleanly");
            RenderCookiesDialog(outputDirectory, Check);
            Check(HomePageLoadsCleanly(), "HomePage XAML loads with shelf context menu handlers");
            Check(ListPageLoadsCleanly(), "ListPage XAML loads with Edit buttons and context menu");
            Check(PageLoads(() => new PlayerBarView()) && PageLoads(() => new NowPlayingView()) && PageLoads(() => new DetailPanelView()),
                "player bar, Now Playing and detail panel XAML load with song options");

            using var service = new OnlineMetadataService(Path.Combine(outputDirectory, "preview-covers"));

            var cleanEdit = new EditDialog("Edit info", "Glass Harbour", "Harbor Lights", "Unknown Album");
            CheckOverlapsDoNotHappen(cleanEdit, Check, "edit dialog buttons");
            var titleBox = FindByName<TextBox>((DependencyObject)cleanEdit.Content, "TitleBox");
            Check(titleBox != null && titleBox.ActualHeight <= 38,
                $"single-line input keeps one padding pass ({titleBox?.ActualHeight:F0}px)");
            var libraryOnly = FindByName<CheckBox>((DependencyObject)cleanEdit.Content, "WriteBox");
            var saveBtn = FindByName<Button>((DependencyObject)cleanEdit.Content, "SaveButton");
            if (libraryOnly != null && saveBtn != null)
            {
                libraryOnly.IsChecked = false;
                cleanEdit.UpdateLayout();
                Check(saveBtn.Content?.ToString() == "Save to library only",
                    "unticking original files shows a clear library-only save label");
                CheckOverlapsDoNotHappen(cleanEdit, Check, "library-only edit dialog buttons");
            }
            SaveContent(cleanEdit, Path.Combine(outputDirectory, "edit-clean.png"));
            cleanEdit.Close();

            var dirtyEdit = new EditDialog("Edit song & file", "Little Mix - Black Magic [MkElfR_NPBI]", "Little Mix", "Unknown Album", trackNumber: 3);
            var writeCheck = FindByName<CheckBox>((DependencyObject)dirtyEdit.Content, "WriteBox");
            Check(writeCheck?.IsChecked == true, "Apply changes to original audio files is on by default");
            Check(dirtyEdit.SongTitle == "Black Magic" && dirtyEdit.Artist == "Little Mix",
                "edit dialog prefills clean title and artist from a messy download name");
            CheckOverlapsDoNotHappen(dirtyEdit, Check, "dirty edit dialog buttons");
            SaveContent(dirtyEdit, Path.Combine(outputDirectory, "edit-dirty.png"));

            dirtyEdit.ApplyLookup("Little Mix", "Get Weird (Deluxe Edition)", "Black Magic", 1);
            Check(dirtyEdit.SongTitle == "Black Magic" && dirtyEdit.Album == "Get Weird (Deluxe Edition)",
                "confirming an online release fills title and album in edit dialog");

            // Drive the rename + cover fields through the public behavior the buttons call.
            var renameCombo = FindByName<ComboBox>((DependencyObject)dirtyEdit.Content, "RenamePatternBox");
            var nameBox = FindByName<TextBox>((DependencyObject)dirtyEdit.Content, "FileNameBox");
            if (renameCombo != null)
            {
                renameCombo.SelectedIndex = 1; // Artist - Title
                dirtyEdit.UpdateLayout();
                Check(nameBox != null && nameBox.Text == "Little Mix - Black Magic",
                    "choosing Artist - Title previews a clean file name stem");
            }

            var singleOutcome = dirtyEdit.BuildOutcome();
            Check(singleOutcome != null && singleOutcome.WriteToFiles && singleOutcome.Title == "Black Magic"
                  && singleOutcome.Album == "Get Weird (Deluxe Edition)" && singleOutcome.TrackNumber == 1
                  && singleOutcome.RenamePattern == TrackFileEditorService.RenameArtistTitle
                  && singleOutcome.CustomFileName == "Little Mix - Black Magic",
                "single-song outcome writes to files by default with pattern rename and online fields");
            dirtyEdit.Close();

            var sampleTracks = new List<Needle.Models.Track>
            {
                new() { FilePath = @"C:\music\a.mp3", Title = "One", Artist = "Alpha", Album = "Old A", TrackNumber = 1 },
                new() { FilePath = @"C:\music\b.mp3", Title = "Two", Artist = "Beta", Album = "Old B", TrackNumber = 2 },
                new() { FilePath = @"C:\music\c.mp3", Title = "Three", Artist = "Beta", Album = "Old C", TrackNumber = 3 }
            };
            var batchEdit = new EditDialog("Edit 3 tracks & files", null, "", "", tracks: sampleTracks);
            CheckOverlapsDoNotHappen(batchEdit, Check, "batch edit dialog buttons");
            var singleRow = FindByName<FrameworkElement>((DependencyObject)batchEdit.Content, "SingleOnlyRow");
            var batchNameBox = FindByName<TextBox>((DependencyObject)batchEdit.Content, "FileNameBox");
            Check(singleRow?.Visibility == Visibility.Collapsed && batchNameBox?.Visibility == Visibility.Collapsed,
                "batch edit hides disabled title/track boxes and the single-file name box");
            var albumBox = FindByName<TextBox>((DependencyObject)batchEdit.Content, "AlbumBox");
            var artistBox = FindByName<TextBox>((DependencyObject)batchEdit.Content, "ArtistBox");
            if (albumBox != null) albumBox.Text = "Shared Album";
            if (artistBox != null) artistBox.Text = string.Empty;
            if (FindByName<ComboBox>((DependencyObject)batchEdit.Content, "RenamePatternBox") is { } batchCombo)
            {
                batchCombo.SelectedIndex = 3; // Track number - Title
                batchEdit.UpdateLayout();
            }
            SaveContent(batchEdit, Path.Combine(outputDirectory, "edit-batch.png"));
            var batchOutcome = batchEdit.BuildOutcome();
            Check(batchOutcome != null && batchOutcome.Album == "Shared Album" && batchOutcome.Artist == null
                  && batchOutcome.Title == null && batchOutcome.RenamePattern == TrackFileEditorService.RenameTrackTitle,
                "batch outcome applies typed album to all, leaves blank artist per-track, and keeps batch title per-track");
            batchEdit.Close();

            // Batch save stays disabled until the user actually edits a field, clears one, or picks a tool.
            var untouchedBatch = new EditDialog("Edit 3 songs", null, "Alpha", "Shared", tracks: sampleTracks);
            var batchSave = FindByName<Button>((DependencyObject)untouchedBatch.Content, "SaveButton");
            Check(batchSave != null && !batchSave.IsEnabled,
                "batch Save is disabled when no field has been changed");
            Check(FindByName<Button>((DependencyObject)untouchedBatch.Content, "ResetButton") is { Visibility: Visibility.Collapsed },
                "Revert to file tags is hidden when selected songs have no library overrides");

            var clearAlbumBtn = FindByName<Button>((DependencyObject)untouchedBatch.Content, "ClearAlbumButton");
            clearAlbumBtn?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(untouchedBatch.BuildOutcome() is { Album: "", Artist: null } && batchSave?.IsEnabled == true,
                "Clear toggle explicitly clears album while leaving artist untouched");

            FindByName<Button>((DependencyObject)untouchedBatch.Content, "BatchToolsButton")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var findBox = FindByName<TextBox>((DependencyObject)untouchedBatch.Content, "FindTitleBox");
            if (findBox != null) findBox.Text = "One";
            if (FindByName<CheckBox>((DependencyObject)untouchedBatch.Content, "RenumberBox") is { } rnBox)
                rnBox.IsChecked = true;
            var batchToolsOutcome = untouchedBatch.BuildOutcome();
            Check(batchToolsOutcome != null && batchToolsOutcome.TitleFind == "One" && batchToolsOutcome.TitleReplace == ""
                  && batchToolsOutcome.RenumberStart == 1,
                "batch find/replace and renumber settings flow into outcome");

            // Invalid track numbers fail inline in the Danger brush, never amber, and block Save.
            var invalidTrackEdit = new EditDialog("Edit song", "Title", "Artist", "Album", trackNumber: 2, hasOverrides: true);
            var tBox = FindByName<TextBox>((DependencyObject)invalidTrackEdit.Content, "TrackBox");
            if (tBox != null) tBox.Text = "abc";
            var trackError = FindByName<TextBlock>((DependencyObject)invalidTrackEdit.Content, "TrackErrorText");
            Check(invalidTrackEdit.BuildOutcome() == null && trackError?.Visibility == Visibility.Visible
                  && trackError.Foreground is SolidColorBrush tc && tc.Color == ((SolidColorBrush)Application.Current.FindResource("DangerBrush")).Color,
                "invalid Track # shows an inline error in DangerBrush and blocks BuildOutcome");
            Check(FindByName<Button>((DependencyObject)invalidTrackEdit.Content, "SaveButton") is { IsEnabled: false },
                "Save button disables live while Track # is invalid");
            Check(FindByName<Button>((DependencyObject)invalidTrackEdit.Content, "ResetButton") is { Visibility: Visibility.Visible },
                "Revert to file tags appears when overrides exist");
            if (tBox != null) tBox.Text = "5";
            Check(invalidTrackEdit.BuildOutcome() is { TrackNumber: 5 }, "correcting Track # clears error and saves typed track number");

            // Manual custom filename is not overwritten by subsequent title edits; rename preview is collision-aware.
            var renameEdit = new EditDialog("Edit song", "Old Title", "Artist", "Album", trackNumber: 1,
                tracks: new List<Needle.Models.Track> { new() { FilePath = @"Z://nonexistent-preview-folder//old.mp3", Title = "Old Title", Artist = "Artist" } });
            if (FindByName<ComboBox>((DependencyObject)renameEdit.Content, "RenamePatternBox") is { } rCombo)
                rCombo.SelectedIndex = 1;
            var customBox = FindByName<TextBox>((DependencyObject)renameEdit.Content, "FileNameBox");
            if (customBox != null) customBox.Text = "My Custom Name";
            if (FindByName<TextBox>((DependencyObject)renameEdit.Content, "TitleBox") is { } titleBox2)
                titleBox2.Text = "Changed Title";
            Check(customBox?.Text == "My Custom Name",
                "typing a custom filename is not overwritten when title changes afterwards");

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

            var applyDialog = new ApplyToFilesDialog(120, wholeLibrary: true, sampleTracks: sampleTracks);
            Check(applyDialog.WriteTags && applyDialog.WriteCovers && applyDialog.RenamePattern == null,
                "bulk apply-to-files defaults to writing tags and covers, keeping file names");
            SaveContent(applyDialog, Path.Combine(outputDirectory, "apply-to-files.png"));
            var preview = FindByName<TextBlock>((DependencyObject)applyDialog.Content, "PreviewText");
            Check(preview?.Text.Contains("One") == true && preview.Text.Contains("Alpha"),
                "bulk apply-to-files previews the actual library tags that will be written");
            applyDialog.Close();

            var progressWindow = new ApplyProgressWindow("Writing to files",
                "Copying Needle's tags and covers into 120 original files on disk.", 120);
            progressWindow.SetProgress(42, 120, "Black Magic", "18 updated · 24 unchanged", "Writing files");
            SaveContent(progressWindow, Path.Combine(outputDirectory, "apply-progress.png"));
            progressWindow.Finish("Updated 118 of 120 files on disk. 2 failed.");
            SaveContent(progressWindow, Path.Combine(outputDirectory, "apply-progress-done.png"));
            Check(progressWindow.IsFinished, "apply progress window reaches a finished state");
            progressWindow.Close();

            var bulkItems = new List<Needle.Models.BulkWriteItemInfo>
            {
                new("One", "Alpha", 1, @"C:\music\a.mp3", true, true, "title: “01 - One” → “One”", false, null, false),
                new("Two", "Beta", 2, @"C:\music\b.mp3", true, false, "album: Old B → New B", false, null, true),
                new("Three", "Beta", 3, @"C:\music\c.mp3", false, false, "", true, "playing now", false)
            };
            var review = new ApplyToFilesDialog(3, wholeLibrary: false, sampleTracks: sampleTracks, items: bulkItems);
            var reviewPreview = FindByName<TextBlock>((DependencyObject)review.Content, "PreviewText");
            var reviewApply = FindByName<Button>((DependencyObject)review.Content, "ApplyButton");
            var reviewSkip = FindByName<TextBlock>((DependencyObject)review.Content, "SkipNoteText");
            var tagsBox = FindByName<CheckBox>((DependencyObject)review.Content, "WriteTagsBox");
            var coversBox = FindByName<CheckBox>((DependencyObject)review.Content, "WriteCoversBox");
            Check(reviewApply?.IsEnabled == true && reviewApply.Content?.ToString() == "Write 1 file"
                  && reviewPreview?.Text.Contains("01 - One") == true && reviewPreview.Text.Contains("cover art")
                  && reviewSkip?.Text.Contains("playing") == true && reviewSkip.Text.Contains("read-only"),
                "bulk review previews real before/after diffs and counts only writable changing files");
            SaveContent(review, Path.Combine(outputDirectory, "apply-review.png"));
            if (tagsBox != null) tagsBox.IsChecked = false;
            Check(reviewPreview?.Text.Contains("01 - One") == false && reviewPreview?.Text.Contains("cover art") == true
                  && reviewApply?.IsEnabled == true,
                "unticking tags removes tag diffs from the live preview while keeping cover art");
            if (coversBox != null) coversBox.IsChecked = false;
            Check(reviewApply?.IsEnabled == false && FindByName<TextBlock>((DependencyObject)review.Content, "SafetyText")?.Text.Contains("Select") == true,
                "unchecking all write options disables Apply with an honest reason");
            SaveContent(review, Path.Combine(outputDirectory, "apply-review-empty.png"));
            review.Close();

            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Black Magic.mp3" };
            Func<string, (string? Error, string? Hint)> renameCheck = raw =>
            {
                if (raw.Length == 0) return ("Enter a file name.", null);
                if (taken.Contains(raw + ".mp3")) return ("“Black Magic.mp3” already exists in this folder — pick another name.", null);
                return (null, $"Will be saved as “{raw}.mp3”");
            };
            var renamePrompt = new PromptDialog("Rename file", "New file name", "Black Magic",
                heading: "Rename file", confirmText: "Rename", extensionSuffix: ".mp3", liveCheck: renameCheck);
            var renameRoot = (DependencyObject)renamePrompt.Content;
            var renameOk = FindByName<Button>(renameRoot, "OkButton");
            var renameInput = FindByName<TextBox>(renameRoot, "InputBox");
            var renameError = FindByName<TextBlock>(renameRoot, "ValidationText");
            var renameHint = FindByName<TextBlock>(renameRoot, "HintText");
            Check(renameOk?.Content?.ToString() == "Rename"
                  && FindByName<Border>(renameRoot, "ExtensionBadge")?.Visibility == Visibility.Visible
                  && renameOk?.IsEnabled == false
                  && renameError?.Foreground is SolidColorBrush eb && eb.Color == ((SolidColorBrush)Application.Current.FindResource("DangerBrush")).Color,
                "quick rename shows inline DangerBrush collision error before closing and labels the button Rename");
            SaveContent(renamePrompt, Path.Combine(outputDirectory, "rename-dialog-error.png"));
            if (renameInput != null) renameInput.Text = "Little Mix - Black Magic";
            Check(renameOk?.IsEnabled == true && renameHint?.Text.Contains("Will be saved as") == true
                  && FindByName<StackPanel>(renameRoot, "ValidationPanel")?.Visibility == Visibility.Collapsed,
                "quick rename clears the inline error and shows the final name as you type");
            SaveContent(renamePrompt, Path.Combine(outputDirectory, "rename-dialog.png"));
            renamePrompt.Close();

            var plainPrompt = new PromptDialog("New playlist", "Playlist name", "My Mix");
            Check(FindByName<Button>((DependencyObject)plainPrompt.Content, "OkButton")?.Content?.ToString() == "Save",
                "plain text prompts keep their Save button");
            plainPrompt.Close();

            RenderAboutCard(outputDirectory, Check);
            RenderDownloadResults(outputDirectory, Check);

            Console.WriteLine(failures == 0 ? "DIALOG CHECKS PASSED" : $"{failures} DIALOG CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        private static void RenderAboutCard(string outputDirectory, Action<bool, string> check)
        {
            var page = new Needle.Views.Pages.SettingsPage
            {
                DataContext = new { AppVersion = "Needle 1.3.0", ShowSettings = true }
            };
            page.Measure(new Size(1200, 900));
            page.Arrange(new Rect(0, 0, 1200, 900));
            page.UpdateLayout();
            var navAbout = FindByName<RadioButton>(page, "NavAbout");
            if (navAbout != null) { navAbout.CommandParameter = "about"; navAbout.IsChecked = true; }
            page.UpdateLayout();
            var about = FindByName<StackPanel>(page, "SectionAbout");
            if (about == null) { check(false, "Settings About section exists"); return; }

            const double width = 900;
            const double height = 150;
            about.Measure(new Size(width, height));
            about.Arrange(new Rect(0, 0, width, height));
            about.UpdateLayout();

            var version = Descendants(about).OfType<TextBlock>().FirstOrDefault(t => t.Text == "Needle 1.3.0");
            var subtitle = Descendants(about).OfType<TextBlock>().FirstOrDefault(t => t.Text == "An offline music player for Windows.");
            check(version != null && subtitle != null
                  && Math.Abs(RectOf(version, about).Left - RectOf(subtitle, about).Left) <= 1,
                "About version and subtitle share the same left edge");
            var aboutImage = Descendants(about).OfType<Image>().FirstOrDefault(i => i.Width == 56);
            check(about.Children.Count > 0 && aboutImage?.Source != null && Needle.App.AppMark != null,
                "About card shows the app icon");

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x17, 0x15)), null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(about) { Stretch = Stretch.None }, null, new Rect(0, 0, width, height));
            }
            var bitmap = new RenderTargetBitmap((int)width * 2, (int)height * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(outputDirectory, "about-card.png"));
            encoder.Save(stream);
        }

        /// <summary>Offline preview of the Download search-result rows (the list from the user's
        /// screenshot): real thumbnail images in place of the old bare note placeholders.</summary>
        private static void RenderDownloadResults(string outputDirectory, Action<bool, string> check)
        {
            var page = new Needle.Views.Pages.DownloadPage();
            if (page.Resources["DownloadResultTemplate"] is not DataTemplate template
                || page.Resources["DownloadResultItem"] is not Style itemStyle)
            {
                check(false, "download result template and item style exist");
                return;
            }

            var items = new List<DownloadResultItem>
            {
                new() { Title = "Black Magic", Artist = "Little Mix", DurationSeconds = 215, Thumbnail = SampleThumbnail(0xE6, 0xA2, 0x3C) },
                new() { Title = "Shout Out to My Ex", Artist = "Little Mix", DurationSeconds = 246, Thumbnail = SampleThumbnail(0x5B, 0x8C, 0xC9) },
                new() { Title = "Touch", Artist = "Little Mix", DurationSeconds = 203, Thumbnail = SampleThumbnail(0x8E, 0x6C, 0xC9) },
                new() { Title = "A song whose thumbnail is still loading", Artist = "Some Artist", DurationSeconds = 180 }
            };

            // Build the rows explicitly so containers are realized off-screen without a live ItemsControl.
            var panel = new StackPanel { Width = 760, Background = Brushes.Transparent };
            var rows = new List<ListBoxItem>();
            foreach (var item in items)
            {
                var row = new ListBoxItem
                {
                    Content = item,
                    ContentTemplate = template,
                    Style = itemStyle,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                rows.Add(row);
                panel.Children.Add(row);
            }
            panel.Measure(new Size(760, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 760, panel.DesiredSize.Height));
            panel.UpdateLayout();

            var first = rows[0];
            check(first.ActualHeight >= 60, $"download result rows are tall enough for cover thumbnails ({first.ActualHeight:F0}px)");
            var firstImage = Descendants(first).OfType<System.Windows.Controls.Image>().FirstOrDefault();
            check(firstImage?.Source != null, "download result row shows the thumbnail image, not just a note placeholder");
            var lastImage = Descendants(rows[3]).OfType<System.Windows.Controls.Image>().FirstOrDefault();
            check(lastImage?.Source == null, "row without a thumbnail keeps the note fallback");

            var height = Math.Max(1, panel.DesiredSize.Height);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x17, 0x15)), null, new Rect(0, 0, 760, height));
                dc.DrawRectangle(new VisualBrush(panel) { Stretch = Stretch.None }, null, new Rect(0, 0, 760, height));
            }
            var bitmap = new RenderTargetBitmap(1520, (int)(height * 2), 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(outputDirectory, "download-results.png"));
            encoder.Save(stream);
        }

        private static BitmapImage SampleThumbnail(byte r, byte g, byte b)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(r, g, b)), null, new Rect(0, 0, 96, 96));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x1A, 0x17, 0x15)), null, new Point(48, 48), 22, 22);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(r, g, b)), null, new Point(48, 48), 6, 6);
            }
            var rtb = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            ms.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.EndInit();
            image.Freeze();
            return image;
        }

        private static void CheckOverlapsDoNotHappen(EditDialog dialog, Action<bool, string> check, string label)
        {
            var root = (FrameworkElement)dialog.Content;
            root.Measure(new Size(620, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, 620, root.DesiredSize.Height));
            root.UpdateLayout();

            var resetBtn = FindByName<Button>(root, "ResetButton");
            var onlineBtn = FindByName<Button>(root, "OnlineButton");
            var cancelBtn = FindByName<Button>(root, "CancelButton");
            var saveBtn = FindByName<Button>(root, "SaveButton");
            check(resetBtn != null && onlineBtn != null && cancelBtn != null && saveBtn != null,
                $"{label}: all four footer/header action buttons found");
            if (resetBtn == null || onlineBtn == null || cancelBtn == null || saveBtn == null) return;

            Rect Box(FrameworkElement b)
            {
                var p = b.TransformToVisual(root).Transform(new Point(0, 0));
                return new Rect(p.X, p.Y, b.ActualWidth, b.ActualHeight);
            }

            var online = Box(onlineBtn);
            var cancel = Box(cancelBtn);
            var save = Box(saveBtn);
            check(cancel.Right <= save.Left + 1 && save.Right <= root.ActualWidth + 1 && save.Bottom <= root.ActualHeight + 1,
                $"{label}: Cancel and Save sit side by side inside window ({cancel.Right:F0}/{save.Left:F0}, {save.Right:F0}/{root.ActualWidth:F0})");
            if (resetBtn.Visibility == Visibility.Visible)
                check(Box(resetBtn).Right <= cancel.Left, $"{label}: Revert button never overlaps Cancel");

            var cover = FindByName<System.Windows.Controls.Image>(root, "CoverImage")?.Parent as FrameworkElement;
            if (cover != null)
                check(online.Bottom <= Box(cover).Top + 1, $"{label}: Look up online sits in header above cover");

            var fields = FindByName<TextBox>(root, "AlbumBox");
            if (fields != null)
                check(Box(fields).Bottom <= Box(cancelBtn).Top, $"{label}: album field sits above footer buttons");
        }

        private static bool PageLoads(Func<System.Windows.UIElement> factory)
        {
            try { return factory() != null; }
            catch (Exception ex) { Console.WriteLine("  page load error: " + ex.Message); return false; }
        }

        private static void RenderCookiesDialog(string outputDirectory, Action<bool, string> check)
        {
            var empty = new CookiesDialog();
            SaveContent(empty, Path.Combine(outputDirectory, "cookies-empty.png"));
            empty.Close();

            var dialog = new CookiesDialog(savedCount: 12, cookiesEnabled: false);
            SaveContent(dialog, Path.Combine(outputDirectory, "cookies-saved.png"));

            var box = FindByName<TextBox>((DependencyObject)dialog.Content, "CookieTextBox");
            var saveBtn = FindByName<Button>((DependencyObject)dialog.Content, "SaveButton");
            check(box != null && saveBtn != null && box.ActualWidth > 400,
                "cookies dialog exposes a wide paste box and save button");

            if (box != null)
            {
                box.Text = "Cookie: SID=abc; HSID=def";
                dialog.UpdateLayout();
                check(dialog.TryBuildSaveOutcome() && dialog.CookieCount == 2
                      && dialog.Action == CookieDialogAction.Save
                      && dialog.NormalizedContent.StartsWith("# Netscape HTTP Cookie File", StringComparison.Ordinal),
                    "pasting a Cookie header in the dialog builds a normalized Netscape cookie file");
                SaveContent(dialog, Path.Combine(outputDirectory, "cookies-filled.png"));

                box.Text = "not cookies at all";
                check(!dialog.TryBuildSaveOutcome(), "dialog refuses invalid cookie text on save");
            }
            dialog.Close();

            var keep = new CookiesDialog(savedCount: 5, cookiesEnabled: false);
            check(keep.TryBuildSaveOutcome() && keep.NormalizedContent.Length == 0 && keep.CookieCount == 5,
                "empty input with saved cookies keeps them and turns them on");
            keep.Close();
        }

        private static bool DownloadPageLoadsCleanly() => PageLoads(() => new Needle.Views.Pages.DownloadPage());
        private static bool HomePageLoadsCleanly() => PageLoads(() => new Needle.Views.Pages.HomePage());
        private static bool ListPageLoadsCleanly() => PageLoads(() => new Needle.Views.Pages.ListPage());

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

            // Let the CheckBox tick's entrance storyboard finish so captures show the checked state.
            root.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
            System.Threading.Thread.Sleep(250);
            root.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Render);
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
            var seen = new HashSet<DependencyObject>();
            return Walk(root, seen);
        }

        private static IEnumerable<DependencyObject> Walk(DependencyObject node, HashSet<DependencyObject> seen)
        {
            if (!seen.Add(node)) yield break;
            yield return node;
            var count = node is Visual ? VisualTreeHelper.GetChildrenCount(node) : 0;
            for (var i = 0; i < count; i++)
            {
                foreach (var nested in Walk(VisualTreeHelper.GetChild(node, i), seen))
                    yield return nested;
            }
            foreach (var logical in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                foreach (var nested in Walk(logical, seen))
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
