using System;
using System.Windows;
using System.Windows.Media;
using Needle.Services;
using Microsoft.Win32;

namespace Needle.Views
{
    public enum CookieDialogAction
    {
        None,
        Save,
        Remove
    }

    /// <summary>
    /// Guided dialog for supplying yt-dlp cookies (a cookies.txt file or pasted cookie text).
    /// Only normalizes and previews here; the caller writes or removes the local cookie file
    /// when the dialog returns <see cref="DialogResult"/> true.
    /// </summary>
    public partial class CookiesDialog : Window
    {
        private readonly int _savedCount;
        private bool _loadedFile;

        public CookieDialogAction Action { get; private set; } = CookieDialogAction.None;
        public string NormalizedContent { get; private set; } = string.Empty;
        public int CookieCount { get; private set; }

        public CookiesDialog(int savedCount = 0, bool cookiesEnabled = false)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            // The steps scroll inside Row 1; keep the whole dialog (including Cancel / Save)
            // within the screen's work area on shorter displays.
            MaxHeight = Math.Max(420, Math.Min(880, SystemParameters.WorkArea.Height - 48));
            _savedCount = savedCount;

            if (_savedCount > 0)
            {
                SavedBanner.Visibility = Visibility.Visible;
                SavedBannerText.Text = cookiesEnabled
                    ? $"Currently saved and turned on: {_savedCount} cookie rows. Add fresh cookies below to replace them, or leave the box empty and close."
                    : $"Currently saved (turned off): {_savedCount} cookie rows. Leave the box empty and press Turn on & close to use them.";
                RemoveButton.Visibility = Visibility.Visible;
            }

            UpdateFeedback();
        }

        private void ChooseFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose the cookies.txt file you exported",
                Filter = "Cookie files (*.txt)|*.txt|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog() != true)
                return;

            var result = CookieJarService.TryReadCookieFile(dialog.FileName);
            if (!result.Success)
            {
                _loadedFile = false;
                FeedbackText.Foreground = (Brush)FindResource("DangerBrush");
                FeedbackText.Text = result.Error;
                return;
            }

            _loadedFile = true;
            CookieTextBox.Text = result.Content;
            UpdateFeedback();
        }

        private void PasteClipboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    CookieTextBox.Text = Clipboard.GetText();
                    UpdateFeedback();
                }
                else
                {
                    FeedbackText.Foreground = (Brush)FindResource("TextSecondary");
                    FeedbackText.Text = "The clipboard is empty. Copy the Cookie header or cookies.txt text first.";
                }
            }
            catch
            {
                FeedbackText.Foreground = (Brush)FindResource("TextSecondary");
                FeedbackText.Text = "The clipboard is busy right now — press Ctrl+V inside the box instead.";
            }
        }

        private void ClearInput_Click(object sender, RoutedEventArgs e)
        {
            CookieTextBox.Clear();
            CookieTextBox.Focus();
        }

        private void CookieTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _loadedFile = false;
            UpdateFeedback();
        }

        private void UpdateFeedback()
        {
            var text = CookieTextBox.Text;
            ClearInputButton.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

            if (string.IsNullOrWhiteSpace(text))
            {
                SaveButton.Content = _savedCount > 0 ? "Turn on & close" : "Save & turn on";
                FeedbackText.Foreground = (Brush)FindResource("TextSecondary");
                FeedbackText.Text = _savedCount > 0
                    ? "Box is empty: saving keeps your existing cookies and turns them on. Paste new cookie data to replace them."
                    : "Nothing added yet. Choose a cookies.txt file above or paste cookie text into the box.";
                return;
            }

            var result = CookieJarService.TryParseCookies(text);
            if (result.Success)
            {
                SaveButton.Content = "Save & turn on";
                FeedbackText.Foreground = (Brush)FindResource("Accent");
                FeedbackText.Text = _loadedFile
                    ? $"Ready: {result.CookieCount} cookies found in your file ({result.DomainSummary}). Press Save & turn on."
                    : $"Looks good: {result.CookieCount} cookies ready ({result.DomainSummary}). Press Save & turn on.";
            }
            else
            {
                SaveButton.Content = "Save & turn on";
                FeedbackText.Foreground = (Brush)FindResource("DangerBrush");
                FeedbackText.Text = result.Error;
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (TryBuildSaveOutcome())
            {
                DialogResult = true;
                Close();
            }
            else
            {
                CookieTextBox.Focus();
            }
        }

        /// <summary>Validates the input and fills the outcome properties without showing anything.
        /// Returns false and keeps the dialog open when there is nothing usable to save.</summary>
        public bool TryBuildSaveOutcome()
        {
            if (string.IsNullOrWhiteSpace(CookieTextBox.Text))
            {
                if (_savedCount > 0)
                {
                    Action = CookieDialogAction.Save;
                    NormalizedContent = string.Empty;
                    CookieCount = _savedCount;
                    return true;
                }

                UpdateFeedback();
                return false;
            }

            var result = CookieJarService.TryParseCookies(CookieTextBox.Text);
            if (!result.Success)
            {
                FeedbackText.Foreground = (Brush)FindResource("DangerBrush");
                FeedbackText.Text = result.Error;
                return false;
            }

            Action = CookieDialogAction.Save;
            NormalizedContent = result.Content;
            CookieCount = result.CookieCount;
            return true;
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var confirm = new ConfirmDialog(
                "Remove saved YouTube cookies?",
                "Needle will delete its local copy of your cookie file. Your browser and your original cookies.txt download are not touched.",
                "Remove",
                danger: true) { Owner = this };
            if (confirm.ShowDialog() != true)
                return;

            Action = CookieDialogAction.Remove;
            DialogResult = true;
            Close();
        }
    }
}
