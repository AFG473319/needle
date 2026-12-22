using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>Wrapped as full-window stories: one card per page, arrow keys or clicks to move, every page exportable as a picture.</summary>
    public partial class WrappedStoryWindow : Window
    {
        public const int CardWidth = 520;
        public const int CardHeight = 600;

        private readonly List<StoryPage> _pages;
        private readonly string _fileStem;
        private int _index;

        public WrappedStoryWindow(WrappedReport report, Window? owner)
        {
            InitializeComponent();
            if (owner != null)
                Owner = owner;
            // Borderless fullscreen over the whole virtual screen: no title bar, no taskbar strip.
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
            _pages = StoryPage.FromReport(report);
            _fileStem = "needle-wrapped-" + report.PeriodLabel.Replace(' ', '-').ToLowerInvariant();

            BuildDots();
            ShowPage(0, animate: false);
        }

        private void BuildDots()
        {
            Dots.Children.Clear();
            for (var i = 0; i < _pages.Count; i++)
            {
                var dot = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Margin = new Thickness(3.5, 0, 3.5, 0),
                    Fill = (Brush)Application.Current.FindResource("TextTertiary"),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Tag = i
                };
                var pageIndex = i;
                dot.MouseLeftButtonUp += (_, _) => GoTo(pageIndex);
                Dots.Children.Add(dot);
            }
        }

        private void ShowPage(int index, bool animate)
        {
            _index = Math.Clamp(index, 0, _pages.Count - 1);
            var page = _pages[_index];

            CardContent.ContentTemplate = (DataTemplate)FindResource(page.TemplateKey);
            CardContent.Content = page;
            PrevButton.Visibility = _index == 0 ? Visibility.Hidden : Visibility.Visible;
            NextButton.Visibility = _index == _pages.Count - 1 ? Visibility.Hidden : Visibility.Visible;
            for (var i = 0; i < Dots.Children.Count; i++)
            {
                var dot = (Ellipse)Dots.Children[i];
                var active = i == _index;
                dot.Fill = active ? (Brush)Application.Current.FindResource("Accent") : (Brush)Application.Current.FindResource("TextTertiary");
                dot.Width = dot.Height = active ? 9 : 7;
            }

            if (!animate) return;
            var slide = new DoubleAnimation(46, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { FillBehavior = FillBehavior.Stop };
            CardSlide.BeginAnimation(TranslateTransform.XProperty, slide);
            Card.BeginAnimation(OpacityProperty, fade);
        }

        private void GoTo(int index) => ShowPage(index, animate: true);

        private void Prev_Click(object sender, RoutedEventArgs e) => GoTo(_index - 1);

        private void Next_Click(object sender, RoutedEventArgs e) => GoTo(_index + 1);

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            switch (e.Key)
            {
                case System.Windows.Input.Key.Right:
                case System.Windows.Input.Key.Space:
                    Next_Click(sender, e);
                    break;
                case System.Windows.Input.Key.Left:
                    Prev_Click(sender, e);
                    break;
                case System.Windows.Input.Key.Escape:
                    Close();
                    break;
            }
        }

        // The card is drawn to a bitmap at twice its size, so the export stays sharp.
        private RenderTargetBitmap RenderCard(int index)
        {
            var page = _pages[index];
            var host = new ContentControl { ContentTemplate = (DataTemplate)FindResource(page.TemplateKey), Content = page };
            // Off screen there is no window to inherit text colour from, so it is set here.
            var border = new Border
            {
                Background = (Brush)Application.Current.FindResource("BgSurface"),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(34, 30, 34, 30),
                Width = CardWidth,
                Height = CardHeight,
                Child = host,
                ClipToBounds = true
            };
            System.Windows.Documents.TextElement.SetForeground(border, (Brush)Application.Current.FindResource("TextPrimary"));
            border.Measure(new Size(CardWidth, CardHeight));
            border.Arrange(new Rect(0, 0, CardWidth, CardHeight));
            border.UpdateLayout();

            const double scale = 2;
            var bitmap = new RenderTargetBitmap((int)(CardWidth * scale), (int)(CardHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(border);
            return bitmap;
        }

        private static void SavePng(RenderTargetBitmap bitmap, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using var stream = new System.IO.FileStream(tempPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write);
                encoder.Save(stream);
                stream.Close();
                System.IO.File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                try { if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath); } catch { }
                throw;
            }
        }

        private string PageName(int index) => $"{_fileStem}-{index + 1:00}-{_pages[index].Slug}.png";

        private void SavePage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save this Wrapped page",
                Filter = "PNG Image (*.png)|*.png",
                FileName = PageName(_index)
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                SavePng(RenderCard(_index), dialog.FileName);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "The page could not be saved: " + ex.Message, "Needle");
            }
        }

        /// <summary>Writes every page as a PNG into the folder. Works before the window is shown.</summary>
        public void ExportAll(string directory)
        {
            for (var i = 0; i < _pages.Count; i++)
                SavePng(RenderCard(i), System.IO.Path.Combine(directory, PageName(i)));
        }

        private void SaveAll_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder for the Wrapped pages" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                ExportAll(dialog.FolderName);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "The pages could not be saved: " + ex.Message, "Needle");
            }
        }
    }
}
