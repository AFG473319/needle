using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>Search, paste-a-link and save downloads with yt-dlp.</summary>
    public partial class DownloadPage : UserControl
    {
        public DownloadPage()
        {
            InitializeComponent();
            Loaded += (_, _) => UpdatePlaceholder();
        }

        private void UpdatePlaceholder()
            => DownloadSearchPlaceholder.Visibility = DownloadSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void DownloadSearchBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlaceholder();

        private void DownloadSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;
            if (DataContext is MainViewModel vm && vm.SearchDownloadsCommand.CanExecute(null))
            {
                vm.SearchDownloadsCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void DownloadResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not DownloadResultItem item)
                return;
            if (DataContext is not MainViewModel vm)
                return;
            vm.SelectedDownloadResult = item;
            if (vm.DownloadSelectedCommand.CanExecute(null))
            {
                vm.DownloadSelectedCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void YtDlpLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch
            {
                // The browser could not be opened; the address is visible in the text.
            }
            e.Handled = true;
        }
    }
}
