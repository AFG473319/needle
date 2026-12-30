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
            TrackList.SelectionChanged += (_, _) => UpdateSelectionBar();
        }

        private List<Track> SelectedTracks() => TrackList.SelectedItems.Cast<Track>().ToList();

        private void UpdateSelectionBar()
        {
            var count = TrackList.SelectedItems.Count;
            SelectionBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SelectionCountText.Text = $"{count} song{(count == 1 ? "" : "s")} selected";
        }

        private void SelectionEdit_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedTracks();
            if (selected.Count > 0)
                Vm.EditTracks(selected);
        }

        private void SelectionWrite_Click(object sender, RoutedEventArgs e)
        {
            var selected = SelectedTracks();
            if (selected.Count > 0)
                Vm.OpenApplyToFiles(selected);
        }

        private void SelectionClear_Click(object sender, RoutedEventArgs e) => TrackList.SelectedItems.Clear();

        private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // A double-click on the heart or row play button belongs to that button only.
            if (AppMenus.FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
                return;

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
            var selected = SelectedTracks();
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            if (e.Key == Key.Escape && selected.Count > 0)
            {
                TrackList.SelectedItems.Clear();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F2 && selected.Count > 0)
            {
                e.Handled = true;
                if (selected.Count == 1)
                    Vm.RenameTrackFile(selected[0]);
                else
                    Vm.EditTracks(selected);
                return;
            }

            if (ctrl && e.Key == Key.E && selected.Count > 0)
            {
                e.Handled = true;
                Vm.EditTracks(selected);
                return;
            }

            if (e.Key != Key.Enter || selected.Count == 0)
                return;

            e.Handled = true;
            Vm.PlayTracks(selected, selected[0]);
        }

        /// <summary>Right-click opens the song menu without touching the left-click selection bar.</summary>
        private void TrackList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void TrackList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // Build and open by hand: swapping ContextMenu during its own opening makes the
            // first right-click swallow the menu, so it only appeared on the second click.
            e.Handled = true;
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return; // the empty area under the rows has no menu

            var selected = SelectedTracks();
            var menuTracks = selected.Contains(track) ? selected : new List<Track> { track };
            var menu = AppMenus.TrackMenu(Vm, menuTracks, track);
            menu.PlacementTarget = TrackList;
            menu.IsOpen = true;
        }

        // The "more" button next to the page's play button. The menu is rebuilt per open, so the
        // last one is kept to tell a closing click from an opening one (see PlayerBarView).
        private ContextMenu? _pageMenu;
        private bool _pageMenuOpenAtPress;
        private bool _pageMenuMousePressed;

        private void PageMoreButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pageMenuOpenAtPress = _pageMenu?.IsOpen == true;
            _pageMenuMousePressed = true;
        }

        private void PageMoreButton_Click(object sender, RoutedEventArgs e)
        {
            var wasOpen = _pageMenuMousePressed ? _pageMenuOpenAtPress : _pageMenu?.IsOpen == true;
            _pageMenuMousePressed = false;
            if (wasOpen)
            {
                _pageMenu!.IsOpen = false;
                return;
            }

            var anchor = (Button)sender;
            var menu = Vm.IsPlaylistPage
                ? AppMenus.PlaylistMenu(Vm, Vm.SelectedPlaylist!, Window.GetWindow(this))
                : AppMenus.PageMenu(Vm, Vm.IsAlbumPage ? Vm.SelectedAlbum?.Tracks
                    : Vm.IsArtistPage ? Vm.SelectedArtist?.Tracks
                    : Vm.IsFolderPage ? Vm.SelectedFolder?.Tracks
                    : TrackList.Items.Cast<Track>().ToList(), anchor);

            menu.PlacementTarget = anchor;
            _pageMenu = menu;
            menu.IsOpen = true;
        }
    }
}
