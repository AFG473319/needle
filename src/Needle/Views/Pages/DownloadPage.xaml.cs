using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>Search, paste-a-link and save downloads with yt-dlp.</summary>
    public partial class DownloadPage : UserControl
    {
        public DownloadPage()
        {
            InitializeComponent();
        }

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

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
                vm.DownloadQuery = string.Empty;
            DownloadSearchBox.Focus();
            e.Handled = true;
        }

        private void DownloadResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is MainViewModel vm && vm.DownloadSelectedCommand.CanExecute(null))
                vm.DownloadSelectedCommand.Execute(null);
        }

        private void DownloadResults_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;
            if (DataContext is MainViewModel vm && vm.DownloadSelectedCommand.CanExecute(null))
            {
                vm.DownloadSelectedCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
