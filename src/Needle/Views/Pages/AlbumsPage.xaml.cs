using System.Windows;
using System.Windows.Controls;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>the album grid.</summary>
    public partial class AlbumsPage : UserControl
    {
        public AlbumsPage()
        {
            InitializeComponent();
        }

        private void Albums_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (DataContext is not MainViewModel vm || e.OriginalSource is not FrameworkElement source || source.DataContext is not AlbumGroup album)
                return;

            e.Handled = true;
            var menu = AppMenus.AlbumMenu(vm, album);
            menu.PlacementTarget = source;
            menu.IsOpen = true;
        }
    }
}
