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
    }
}
