using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>The album grid.</summary>
    public partial class AlbumsPage : UserControl
    {
        public AlbumsPage()
        {
            InitializeComponent();
        }

        private void Albums_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var album = AppMenus.FindDataContext<AlbumGroup>(e.OriginalSource as DependencyObject);
            if (album == null)
                return;
            var vm = (MainViewModel)DataContext;
            var menu = AppMenus.AlbumMenu(vm, album);
            menu.PlacementTarget = e.OriginalSource as UIElement ?? this;
            menu.IsOpen = true;
        }
    }
}
