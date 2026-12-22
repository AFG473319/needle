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

            menu.Items.Add(Item(one ? "Play" : $"Play {tracks.Count} tracks", "I.Play", () => vm.PlayTracks(tracks, anchor)));
            menu.Items.Add(Item(one ? "Play next" : $"Play {tracks.Count} tracks next", "I.PlayNext", () => vm.PlayTracksNext(tracks)));
            menu.Items.Add(Item(one ? "Add to queue" : $"Add {tracks.Count} tracks to queue", "I.AddToQueue", () => vm.AddTracksToQueue(tracks)));
            menu.Items.Add(PlaylistMenu(vm, tracks));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(one ? "Edit info…" : "Edit selected…", "I.Edit", () => vm.EditTracks(tracks)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(allFavorite ? "Remove from Favorites" : "Add to Favorites", "I.Heart", () => vm.SetTracksFavorite(tracks, !allFavorite)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Show in folder", "I.FolderOpen", () => ShowInFolder(anchor)));

            if (vm.IsPlaylistPage)
            {
                menu.Items.Add(new Separator());
                if (one)
                {
                    menu.Items.Add(Item("Move up", "I.ArrowUp", () => vm.MovePlaylistTrackUpCommand.Execute(anchor)));
                    menu.Items.Add(Item("Move down", "I.ArrowDown", () => vm.MovePlaylistTrackDownCommand.Execute(anchor)));
                }
                menu.Items.Add(Item(one ? "Remove from this playlist" : $"Remove {tracks.Count} tracks from this playlist", "I.Minus",
                    () => vm.RemoveTracksFromSelectedPlaylist(tracks)));
            }

            return menu;
        }

        public static ContextMenu QueueMenu(MainViewModel vm, IReadOnlyList<Track> tracks, Track anchor, IList? items = null)
        {
            var one = tracks.Count == 1;
            var menu = new ContextMenu();

            // Resolve real positions from the list so the action hits the clicked row even if
            // the same Track object was queued more than once.
            var anchorIndex = items?.IndexOf(anchor) ?? -1;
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

            var indices = items == null ? null : tracks.Select(t => items.IndexOf(t)).Where(i => i >= 0).ToList();
            var label = one ? "Remove from queue" : $"Remove {tracks.Count} tracks from queue";
            if (indices is { Count: > 0 })
                menu.Items.Add(Item(label, "I.Minus", () => vm.RemoveQueueTracksAt(indices)));
            else
                menu.Items.Add(Item(label, "I.Minus", () => vm.RemoveTracksFromQueue(tracks)));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clear queue", "I.Trash", () => vm.ClearQueueCommand.Execute(null)));
            return menu;
        }

        /// <summary>Submenu listing every playlist, or the way to make the first one.</summary>
        public static MenuItem PlaylistMenu(MainViewModel vm, IReadOnlyList<Track> tracks)
        {
            var menu = new MenuItem { Header = "Add to playlist", Icon = MenuIcon("I.PlaylistPlus") };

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

        /// <summary>Actions for a playlist in the sidebar.</summary>
        public static ContextMenu PlaylistMenu(MainViewModel vm, Playlist playlist, Window owner)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Play", "I.Play", () => vm.PlayPlaylistCommand.Execute(playlist)));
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

            menu.Items.Add(Item($"Play {tracks.Count} tracks next", "I.PlayNext", () => vm.PlayTracksNext(tracks)));
            menu.Items.Add(Item($"Add {tracks.Count} tracks to queue", "I.AddToQueue", () => vm.AddTracksToQueue(tracks)));
            menu.Items.Add(PlaylistMenu(vm, tracks));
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
