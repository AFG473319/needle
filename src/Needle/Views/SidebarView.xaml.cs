using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>Navigation, the playlist list and the library summary.</summary>
    public partial class SidebarView : UserControl
    {
        private MainViewModel Vm => (MainViewModel)DataContext;

        public SidebarView()
        {
            InitializeComponent();
        }

        private void PlaylistSidebar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is Playlist playlist)
                Vm.OpenPlaylistCommand.Execute(playlist);
        }

        private void PlaylistSidebar_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            if (AppMenus.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not Playlist playlist)
                return;

            var menu = AppMenus.PlaylistMenu(Vm, playlist, Window.GetWindow(this));
            menu.PlacementTarget = PlaylistSidebar;
            menu.IsOpen = true;
        }
    }
}
