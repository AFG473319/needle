using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    public sealed partial class MainViewModel
    {

        // Favorites and playlists
        public Playlist? SelectedPlaylist
        {
            get => _selectedPlaylist;
            set
            {
                if (SetProperty(ref _selectedPlaylist, value))
                {
                    RefreshSelectedPlaylistTracks();
                    UpdatePageState();
                }
            }
        }

        private void ToggleFavorite(Track? track)
        {
            if (track != null)
                SetTracksFavorite(new[] { track }, !track.IsFavorite);
        }

        public void SetTracksFavorite(IReadOnlyList<Track> tracks, bool favorite)
        {
            var changed = false;
            try
            {
                foreach (var t in tracks)
                {
                    if (t == null || t.IsFavorite == favorite)
                        continue;
                    _db.SetFavorite(t.Id, favorite);
                    t.IsFavorite = favorite;
                    changed = true;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not update Favorites: {ex.Message}";
            }

            if (changed)
            {
                if (CurrentPage == NavPage.Favorites)
                    RefreshDisplayedTracks();
                if (CurrentTrack != null && tracks.Any(t => ReferenceEquals(t, CurrentTrack)))
                    PlaybackVisualStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void InsertPlaylistSorted(Playlist playlist)
        {
            var index = 0;
            while (index < Playlists.Count
                && string.Compare(Playlists[index].Name, playlist.Name, StringComparison.OrdinalIgnoreCase) < 0)
                index++;
            Playlists.Insert(index, playlist);
        }

        private void RefreshPlaylists()
        {
            var keepId = SelectedPlaylist?.Id;
            Playlists.Clear();
            foreach (var p in _db.GetPlaylists())
                Playlists.Add(p);

            // Do not auto-open the first playlist: the Playlists landing page lists them all,
            // and a rescan must not yank the user out of it into an arbitrary playlist.
            if (keepId.HasValue)
                SelectedPlaylist = Playlists.FirstOrDefault(p => p.Id == keepId.Value);
        }

        private void RefreshSelectedPlaylistTracks()
        {
            PlaylistTracks.Clear();
            if (SelectedPlaylist != null)
            {
                var tracks = WithEffectiveTags(_db.GetPlaylistTracks(SelectedPlaylist.Id));
                foreach (var t in tracks)
                {
                    var live = _allTracks.FirstOrDefault(a => a.Id == t.Id);
                    PlaylistTracks.Add(live ?? t);
                }
                SelectedPlaylist.TrackCount = PlaylistTracks.Count;
            }

            UpdatePlaylistCovers();
            if (CurrentPage == NavPage.Playlists && !IsSearching)
                RefreshDisplayedTracks();
        }

        private void CreatePlaylist()
        {
            var name = RequestTextPrompt?.Invoke("New Playlist", "Playlist name:", "My Playlist", "Create");
            if (string.IsNullOrWhiteSpace(name)) return;

            Playlist created;
            try { created = _db.CreatePlaylist(name.Trim()); }
            catch (Exception ex) { StatusMessage = $"Could not create the playlist: {ex.Message}"; return; }
            InsertPlaylistSorted(created);
            SelectedPlaylist = created;
            StatusMessage = $"Created playlist \"{created.Name}\".";
        }

        private void RenamePlaylist(Playlist? playlist)
        {
            if (playlist == null) return;
            var name = RequestTextPrompt?.Invoke("Rename Playlist", "New name:", playlist.Name, "Rename");
            if (string.IsNullOrWhiteSpace(name)) return;

            try
            {
                var wasSelected = ReferenceEquals(SelectedPlaylist, playlist);
                _db.RenamePlaylist(playlist.Id, name.Trim());
                playlist.Name = name.Trim();
                Playlists.Remove(playlist);
                InsertPlaylistSorted(playlist);
                // Removing the selected item clears the ListBox's TwoWay selection on the way out.
                if (wasSelected)
                    SelectedPlaylist = playlist;
                OnPropertyChanged(nameof(PageTitle));
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not rename the playlist: {ex.Message}";
            }
        }

        private void DeletePlaylist(Playlist? playlist)
        {
            if (playlist == null) return;
            try
            {
                var wasSelected = SelectedPlaylist?.Id == playlist.Id;
                _db.DeletePlaylist(playlist.Id);
                Playlists.Remove(playlist);
                if (wasSelected)
                    SelectedPlaylist = null; // setter refreshes tracks and page state
                StatusMessage = $"Deleted playlist \"{playlist.Name}\".";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not delete the playlist: {ex.Message}";
            }
        }

        public void AddTrackToPlaylist(Playlist playlist, Track track)
        {
            AddTracksToPlaylist(playlist, new[] { track });
        }

        public void AddTracksToPlaylist(Playlist playlist, IReadOnlyList<Track> tracks)
        {
            var list = tracks.Where(t => t != null).ToList();
            if (list.Count == 0) return;

            int added;
            try
            {
                added = 0;
                foreach (var t in list)
                    if (_db.AddTrackToPlaylist(playlist.Id, t.Id))
                        added++;
                playlist.TrackCount = _db.GetPlaylistTracks(playlist.Id).Count;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not add tracks to {playlist.Name}: {ex.Message}";
                return;
            }
            if (SelectedPlaylist?.Id == playlist.Id)
                RefreshSelectedPlaylistTracks();

            StatusMessage = added == 0
                ? $"Already in {playlist.Name}."
                : added == list.Count && list.Count == 1
                    ? $"Added “{list[0].Title}” to {playlist.Name}"
                    : added == list.Count
                        ? $"{added} tracks added to {playlist.Name}"
                        : $"{added} of {list.Count} tracks added to {playlist.Name} (the rest were already there)";
        }

        public void RemoveTracksFromSelectedPlaylist(IReadOnlyList<Track> tracks)
        {
            if (SelectedPlaylist == null) return;

            try
            {
                var any = false;
                foreach (var t in tracks.Where(t => t != null))
                {
                    _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, t.Id);
                    any = true;
                }
                if (any)
                    RefreshSelectedPlaylistTracks();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not remove tracks from the playlist: {ex.Message}";
            }
        }

        private void RemoveFromSelectedPlaylist(Track? track)
        {
            if (track == null || SelectedPlaylist == null) return;
            try
            {
                _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, track.Id);
                RefreshSelectedPlaylistTracks();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not remove the track from the playlist: {ex.Message}";
            }
        }

        private void MoveSelectedPlaylistTrack(Track? track, int delta)
        {
            if (track == null || SelectedPlaylist == null) return;
            var idx = PlaylistTracks.IndexOf(track);
            var target = idx + delta;
            if (idx < 0 || target < 0 || target >= PlaylistTracks.Count) return;

            PlaylistTracks.Move(idx, target);
            try
            {
                _db.ReplacePlaylistOrder(SelectedPlaylist.Id, PlaylistTracks.Select(t => t.Id).ToList());
                // Rebuild the displayed snapshot: a plain Move leaves row-number bindings stale.
                RefreshDisplayedTracks();
                UpdatePlaylistCovers();
            }
            catch
            {
                RefreshSelectedPlaylistTracks();
            }
        }


    }
}
