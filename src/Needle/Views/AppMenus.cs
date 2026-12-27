using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using Needle.Controls;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The context menus shared by the track list, the queue, the playlist sidebar and page headers.</summary>
    internal static class AppMenus
    {
        public static MenuItem Item(string header, string iconKey, Action action)
        {
            var item = new MenuItem { Header = header, Icon = MenuIcon(iconKey) };
            item.Click += (_, _) => action();
            return item;
        }

        public static Icon MenuIcon(string geometryKey)
            => new()
            {
                Data = Application.Current?.TryFindResource(geometryKey) as Geometry ?? Geometry.Empty,
                Width = 16,
                Height = 16
            };

        /// <summary>Play, queue, playlist, favorite and folder actions for the selected tracks.</summary>
        public static ContextMenu TrackMenu(MainViewModel vm, IReadOnlyList<Track> tracks, Track anchor)
        {
            var allFavorite = tracks.All(t => t.IsFavorite);
            var one = tracks.Count == 1;
            var menu = new ContextMenu();

            menu.Items.Add(Item(one ? "Play song" : $"Play {tracks.Count} songs", "I.Play", () => vm.PlayTracks(tracks, anchor)));
            menu.Items.Add(Item(one ? "Play next" : $"Play {tracks.Count} songs next", "I.PlayNext", () => vm.PlayTracksNext(tracks)));
            menu.Items.Add(Item(one ? "Add to queue" : $"Add {tracks.Count} songs to queue", "I.AddToQueue", () => vm.AddTracksToQueue(tracks)));
            menu.Items.Add(PlaylistMenu(vm, tracks, one ? "Add to playlist" : $"Add {tracks.Count} songs to playlist"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(one ? "Edit info…" : "Edit selected…", "I.Edit", () => vm.EditTracks(tracks)));
            menu.Items.Add(Item(allFavorite ? "Remove from Favorites" : "Add to Favorites", "I.Heart", () => vm.SetTracksFavorite(tracks, !allFavorite)));
            menu.Items.Add(Item("Show in folder", "I.FolderOpen", () => ShowInFolder(anchor)));

            if (vm.IsPlaylistPage)
            {
                menu.Items.Add(new Separator());
                if (one)
                {
                    menu.Items.Add(Item("Move up", "I.ArrowUp", () => vm.MovePlaylistTrackUpCommand.Execute(anchor)));
                    menu.Items.Add(Item("Move down", "I.ArrowDown", () => vm.MovePlaylistTrackDownCommand.Execute(anchor)));
                }
                menu.Items.Add(Item(one ? "Remove from this playlist" : $"Remove {tracks.Count} songs from this playlist", "I.Minus",
                    () => vm.RemoveTracksFromSelectedPlaylist(tracks)));
            }

            return menu;
        }

        public static ContextMenu QueueMenu(MainViewModel vm, IReadOnlyList<Track> tracks, Track anchor, ListView? listView = null, int clickedIndex = -1)
        {
            var one = tracks.Count == 1;
            var menu = new ContextMenu();

            // Use the clicked row's real position, never IndexOf(track): the same Track instance
            // can be queued at several positions, and IndexOf always finds the first one.
            var anchorIndex = listView != null && clickedIndex >= 0 && clickedIndex < listView.Items.Count
                ? clickedIndex
                : -1;
            if (anchorIndex >= 0)
                menu.Items.Add(Item("Play now", "I.Play", () => vm.PlayQueueTrackAt(anchorIndex)));
            else
                menu.Items.Add(Item("Play now", "I.Play", () => vm.PlayQueueTrackCommand.Execute(anchor)));

            if (one)
            {
                if (anchorIndex >= 0)
                {
                    menu.Items.Add(Item("Move up", "I.ArrowUp", () => vm.MoveQueueItemAt(anchorIndex, -1)));
                    menu.Items.Add(Item("Move down", "I.ArrowDown", () => vm.MoveQueueItemAt(anchorIndex, 1)));
                }
                else
                {
                    menu.Items.Add(Item("Move up", "I.ArrowUp", () => vm.MoveQueueUpCommand.Execute(anchor)));
                    menu.Items.Add(Item("Move down", "I.ArrowDown", () => vm.MoveQueueDownCommand.Execute(anchor)));
                }
            }

            // Single-selection lists resolve Remove to the clicked row, not the first
            // occurrence of the same Track instance in the queue.
            var indices = listView == null ? null
                : one && anchorIndex >= 0 && ReferenceEquals(listView.Items[anchorIndex], anchor)
                    ? new List<int> { anchorIndex }
                    : SelectedQueueIndices(listView, tracks);
            var label = one ? "Remove from queue" : $"Remove {tracks.Count} songs from queue";
            if (indices is { Count: > 0 })
                menu.Items.Add(Item(label, "I.Minus", () => vm.RemoveQueueTracksAt(indices)));
            else
                menu.Items.Add(Item(label, "I.Minus", () => vm.RemoveTracksFromQueue(tracks)));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clear queue", "I.Trash", () => vm.ClearQueueCommand.Execute(null)));
            return menu;
        }

        /// <summary>Consumes one occurrence per selected Track as it walks the rows, so selecting
        /// both copies of a duplicated song removes both rather than the first one twice.</summary>
        private static List<int> SelectedQueueIndices(ListView list, IReadOnlyList<Track> selected)
        {
            var remaining = new Dictionary<Track, int>(ReferenceEqualityComparer.Instance);
            foreach (var t in selected)
            {
                if (t != null)
                    remaining[t] = remaining.GetValueOrDefault(t) + 1;
            }
            var indices = new List<int>();
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (list.Items[i] is not Track t || !remaining.TryGetValue(t, out var count) || count <= 0)
                    continue;
                indices.Add(i);
                remaining[t] = count - 1;
            }
            return indices;
        }

        /// <summary>Handles the ✕ button in a queue row using its real row index, so removing one
        /// of two copies of the same song removes the one that was clicked.</summary>
        public static bool TryRemoveQueueRow(DependencyObject? source, ListView list, MainViewModel vm)
        {
            var button = FindAncestor<Button>(source);
            if (button == null || button.Name != "Remove")
                return false;

            var container = FindAncestor<ListViewItem>(button);
            if (container == null || !ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(container), list))
                return false;

            var index = list.ItemContainerGenerator.IndexFromContainer(container);
            if (index < 0)
                return false;

            vm.RemoveQueueTracksAt(new[] { index });
            return true;
        }

        /// <summary>Submenu listing every playlist, or the way to make the first one.</summary>
        public static MenuItem PlaylistMenu(MainViewModel vm, IReadOnlyList<Track> tracks, string header = "Add to playlist")
        {
            var menu = new MenuItem { Header = header, Icon = MenuIcon("I.PlaylistPlus") };

            if (vm.Playlists.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No playlists yet", IsEnabled = false });
                menu.Items.Add(Item("New playlist…", "I.Plus", () =>
                {
                    vm.CreatePlaylistCommand.Execute(null);
                    if (vm.SelectedPlaylist != null)
                        vm.AddTracksToPlaylist(vm.SelectedPlaylist, tracks);
                }));
                return menu;
            }

            foreach (var playlist in vm.Playlists)
            {
                var target = playlist;
                var item = new MenuItem { Header = target.Name };
                item.Click += (_, _) => vm.AddTracksToPlaylist(target, tracks);
                menu.Items.Add(item);
            }

            return menu;
        }

        /// <summary>Actions for an album tile in the Albums grid.</summary>
        public static ContextMenu AlbumMenu(MainViewModel vm, AlbumGroup album)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play album", "I.Play", () => vm.PlayAlbumCommand.Execute(album)));
            menu.Items.Add(Item("Shuffle album", "I.Shuffle", () => vm.ShuffleAlbumCommand.Execute(album)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Play album next", "I.PlayNext", () => vm.PlayTracksNext(album.Tracks)));
            menu.Items.Add(Item("Add album to queue", "I.AddToQueue", () => vm.AddTracksToQueue(album.Tracks)));
            menu.Items.Add(PlaylistMenu(vm, album.Tracks, "Add album to playlist"));
            return menu;
        }

        /// <summary>Actions for an artist tile: playback plus the picture commands.</summary>
        public static ContextMenu ArtistMenu(MainViewModel vm, ArtistGroup artist)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play artist", "I.Play", () => vm.PlayArtistCommand.Execute(artist)));
            menu.Items.Add(Item("Shuffle artist", "I.Shuffle", () => vm.ShuffleArtistCommand.Execute(artist)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Play all songs next", "I.PlayNext", () => vm.PlayTracksNext(artist.Tracks)));
            menu.Items.Add(Item("Add all songs to queue", "I.AddToQueue", () => vm.AddTracksToQueue(artist.Tracks)));
            menu.Items.Add(PlaylistMenu(vm, artist.Tracks, "Add all songs to playlist"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Choose image…", "I.Image", () => vm.ChooseArtistImageCommand.Execute(artist)));
            if (artist.HasImage)
                menu.Items.Add(Item("Reset image", "I.Undo", () => vm.ResetArtistImageCommand.Execute(artist)));
            return menu;
        }

        /// <summary>Actions for a card on the Home shelves, scoped to the song or album shown.</summary>
        public static ContextMenu ShelfItemMenu(MainViewModel vm, ShelfItem item)
        {
            if (item.Track != null)
                return SongCardMenu(vm, item.Track);
            if (item.Album != null)
                return AlbumCardMenu(vm, item.Album);
            return new ContextMenu();
        }

        private static ContextMenu SongCardMenu(MainViewModel vm, Track track)
        {
            var one = new[] { track };
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play song", "I.Play", () => vm.PlayList(one, 0, shuffle: false)));
            menu.Items.Add(Item("Play next", "I.PlayNext", () => vm.PlayTracksNext(one)));
            menu.Items.Add(Item("Add to queue", "I.AddToQueue", () => vm.AddTracksToQueue(one)));
            menu.Items.Add(PlaylistMenu(vm, one));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(track.IsFavorite ? "Remove from Favorites" : "Add to Favorites", "I.Heart",
                () => vm.SetTracksFavorite(one, !track.IsFavorite)));
            menu.Items.Add(Item("Edit info…", "I.Edit", () => vm.EditTracks(one)));
            menu.Items.Add(Item("Show in folder", "I.FolderOpen", () => ShowInFolder(track)));
            return menu;
        }

        private static ContextMenu AlbumCardMenu(MainViewModel vm, AlbumGroup album)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play album", "I.Play", () => vm.PlayAlbumCommand.Execute(album)));
            menu.Items.Add(Item("Open album", "I.Disc", () => vm.OpenAlbumCommand.Execute(album)));
            menu.Items.Add(Item("Shuffle album", "I.Shuffle", () => vm.ShuffleAlbumCommand.Execute(album)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Play album next", "I.PlayNext", () => vm.PlayTracksNext(album.Tracks)));
            menu.Items.Add(Item("Add album to queue", "I.AddToQueue", () => vm.AddTracksToQueue(album.Tracks)));
            menu.Items.Add(PlaylistMenu(vm, album.Tracks, "Add album to playlist"));
            return menu;
        }

        /// <summary>Finds the nearest element in the visual tree whose DataContext is the wanted type.</summary>
        public static T? FindDataContext<T>(DependencyObject? node) where T : class
        {
            while (node != null)
            {
                if (node is FrameworkElement element && element.DataContext is T match)
                    return match;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        /// <summary>Actions for a playlist in the sidebar.</summary>
        public static ContextMenu PlaylistMenu(MainViewModel vm, Playlist playlist, Window owner)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play playlist", "I.Play", () => vm.PlayPlaylistCommand.Execute(playlist)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename", "I.Edit", () => vm.RenamePlaylistCommand.Execute(playlist)));
            menu.Items.Add(Item("Delete", "I.Trash", () => ConfirmDeletePlaylist(vm, playlist, owner)));
            return menu;
        }

        /// <summary>The "more" button on an album, artist or folder page.</summary>
        public static ContextMenu PageMenu(MainViewModel vm, IReadOnlyList<Track>? tracks, UIElement target)
        {
            var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
            if (tracks == null || tracks.Count == 0)
                return menu;

            menu.Items.Add(Item($"Play {tracks.Count} songs next", "I.PlayNext", () => vm.PlayTracksNext(tracks)));
            menu.Items.Add(Item($"Add {tracks.Count} songs to queue", "I.AddToQueue", () => vm.AddTracksToQueue(tracks)));
            menu.Items.Add(PlaylistMenu(vm, tracks, $"Add {tracks.Count} songs to playlist"));
            return menu;
        }

        public static void ConfirmDeletePlaylist(MainViewModel vm, Playlist playlist, Window owner)
        {
            var dialog = new ConfirmDialog(
                "Delete playlist?",
                $"“{playlist.Name}” will be removed. The songs themselves stay in your library.",
                "Delete",
                danger: true) { Owner = owner };

            if (dialog.ShowDialog() == true)
                vm.DeletePlaylistCommand.Execute(playlist);
        }

        public static void ShowInFolder(Track track)
        {
            if (!File.Exists(track.FilePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.FilePath}\"") { UseShellExecute = true });
            }
            catch (Exception)
            {
                // Explorer could not be opened; nothing else to do.
            }
        }

        /// <summary>Scrolls to a queue position rather than a Track instance, so duplicate
        /// entries scroll to the exact current row.</summary>
        public static void ScrollQueueToIndex(ListView list, int index)
        {
            if (index < 0 || index >= list.Items.Count)
                return;
            var panel = FindVisualChild<VirtualizingStackPanel>(list);
            if (panel != null)
            {
                try { panel.BringIndexIntoViewPublic(index); return; } catch { }
            }
            list.ScrollIntoView(list.Items[index]);
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match)
                    return match;
                if (FindVisualChild<T>(child) is T nested)
                    return nested;
            }
            return null;
        }

        public static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T match)
                    return match;
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }
    }
}
