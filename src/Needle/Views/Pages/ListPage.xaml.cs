using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>The track list: the library, favorites, search results, an album, artist, folder or playlist.</summary>
    public partial class ListPage : UserControl
    {
        private MainViewModel Vm => (MainViewModel)DataContext;

        public ListPage()
        {
            InitializeComponent();
        }

        private List<Track> SelectedTracks() => TrackList.SelectedItems.Cast<Track>().ToList();

        private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return;

            e.Handled = true;
            var selected = SelectedTracks();
            if (selected.Count > 1)
                Vm.PlayTracks(selected, track);
            else
                Vm.PlayTrackCommand.Execute(track);
        }

        private void TrackList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;

            var selected = SelectedTracks();
            if (selected.Count == 0)
                return;

            e.Handled = true;
            Vm.PlayTracks(selected, selected[0]);
        }

        private void TrackList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return; // the empty area under the rows has no menu

            // A right-click on a row that is not part of the selection selects that row instead
            if (!TrackList.SelectedItems.Contains(track))
                TrackList.SelectedItem = track;

            TrackList.ContextMenu = AppMenus.TrackMenu(Vm, SelectedTracks(), track);
        }

        // The "more" button next to the page's play button
        private void PageMoreButton_Click(object sender, RoutedEventArgs e)
        {
            var playlist = Vm.SelectedPlaylist;
            var menu = Vm.IsPlaylistPage
                ? AppMenus.PlaylistMenu(Vm, playlist!, Window.GetWindow(this))
                : AppMenus.PageMenu(Vm, Vm.IsAlbumPage ? Vm.SelectedAlbum?.Tracks
                    : Vm.IsArtistPage ? Vm.SelectedArtist?.Tracks
                    : Vm.SelectedFolder?.Tracks, PageMoreButton);

            menu.PlacementTarget = PageMoreButton;
            menu.IsOpen = true;
        }
    }
}
