using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Needle.Views
{
    public partial class PromptDialog : Window
    {
        public string? ResponseText { get; private set; }

        private readonly Func<string, (string? Error, string? Hint)>? _liveCheck;

        public PromptDialog(
            string title,
            string label,
            string defaultValue,
            string? heading = null,
            string? confirmText = null,
            string? extensionSuffix = null,
            Func<string, (string? Error, string? Hint)>? liveCheck = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            Title = title;
            _liveCheck = liveCheck;
            PromptHeading.Text = heading ?? title;
            PromptLabel.Text = label;
            OkButton.Content = confirmText ?? "Save";
            InputBox.Text = defaultValue;
            InputBox.TextChanged += (_, _) => ValidateLive();

            if (!string.IsNullOrEmpty(extensionSuffix))
            {
                ExtensionText.Text = extensionSuffix;
                ExtensionBadge.Visibility = Visibility.Visible;
            }

            ValidateLive();
            Loaded += (_, _) =>
            {
                InputBox.Focus();
                InputBox.SelectAll();
                ValidateLive();
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { DialogResult = false; Close(); }
            };
        }

        private void ValidateLive()
        {
            if (InputBox == null || ValidationPanel == null || OkButton == null) return;
            if (_liveCheck == null)
            {
                ValidationPanel.Visibility = Visibility.Collapsed;
                InputBorder.ClearValue(Border.BorderBrushProperty);
                OkButton.IsEnabled = true;
                return;
            }

            var (error, hint) = _liveCheck(InputBox.Text.Trim());
            ValidationText.Text = error ?? string.Empty;
            ValidationPanel.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
            if (string.IsNullOrEmpty(error))
                InputBorder.ClearValue(Border.BorderBrushProperty);
            else
                InputBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("DangerBrush");

            HintText.Text = hint ?? string.Empty;
            HintText.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
            OkButton.IsEnabled = string.IsNullOrEmpty(error);
        }

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_liveCheck != null)
            {
                var (error, _) = _liveCheck(InputBox.Text.Trim());
                if (!string.IsNullOrEmpty(error))
                {
                    ValidateLive();
                    return;
                }
            }
            ResponseText = InputBox.Text.Trim();
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
