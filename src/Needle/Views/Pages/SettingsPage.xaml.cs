using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Needle.ViewModels;
using Needle.Views;

namespace Needle.Views.Pages
{
    /// <summary>Library, sound, metadata, online, window and keyboard settings.</summary>
    public partial class SettingsPage : UserControl
    {
        private DispatcherTimer? _savedTimer;

        private MainViewModel? Vm => DataContext as MainViewModel;

        public SettingsPage()
        {
            InitializeComponent();
            Loaded += (_, _) => UpdatePlaceholders();
        }

        private void OpenMusicFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = Vm?.MusicFolder;
            if (string.IsNullOrWhiteSpace(folder))
                return;
            try
            {
                if (System.IO.Directory.Exists(folder))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch
            {
                // Explorer could not be opened; nothing else to do.
            }
        }

        /// <summary>Clicking anywhere on a settings row toggles its switch, not just the small control.</summary>
        private void ToggleRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null)
                return;
            if (sender is FrameworkElement { Tag: CheckBox box } && box.IsEnabled)
                box.IsChecked = !(box.IsChecked == true);
        }

        private void UpdatePlaceholders()
        {
            UpdatePlaceholder(BlocklistBox, BlocklistPlaceholder);
            UpdatePlaceholder(ProxyBox, ProxyPlaceholder);
        }

        private static void UpdatePlaceholder(TextBox? box, TextBlock? placeholder)
        {
            if (box == null || placeholder == null)
                return;
            placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BlocklistBox_TextChanged(object sender, TextChangedEventArgs e)
            => UpdatePlaceholder(BlocklistBox, BlocklistPlaceholder);

        private void ProxyBox_TextChanged(object sender, TextChangedEventArgs e)
            => UpdatePlaceholder(ProxyBox, ProxyPlaceholder);

        private void BlocklistBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            BlocklistBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            ShowSaved(BlocklistSavedText);
        }

        private void ProxyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ProxyBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            ShowSaved(ProxySavedText);
        }

        private void ShowSaved(TextBlock label)
        {
            BlocklistSavedText.Visibility = Visibility.Collapsed;
            ProxySavedText.Visibility = Visibility.Collapsed;
            label.Visibility = Visibility.Visible;

            _savedTimer?.Stop();
            _savedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _savedTimer.Tick += (_, _) =>
            {
                _savedTimer?.Stop();
                label.Visibility = Visibility.Collapsed;
            };
            _savedTimer.Start();
        }
    }
}
