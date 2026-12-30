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

        private void PlaylistSidebar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // The playlist list does not scroll on its own; let the wheel move the whole sidebar.
            e.Handled = true;
            SidebarScroll.ScrollToVerticalOffset(SidebarScroll.VerticalOffset - e.Delta);
        }

        private void PlaylistSidebar_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && PlaylistSidebar.SelectedItem is Playlist playlist)
            {
                Vm.OpenPlaylistCommand.Execute(playlist);
                e.Handled = true;
            }
        }

        private void PlaylistSidebar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Arrow-key navigation should open the playlist too, not just change the hidden selection.
            if (PlaylistSidebar.SelectedItem is Playlist playlist
                && !ReferenceEquals(playlist, Vm.SelectedPlaylist))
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
