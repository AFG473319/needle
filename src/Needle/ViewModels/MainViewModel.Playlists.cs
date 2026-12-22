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
            foreach (var t in tracks)
            {
                if (t == null || t.IsFavorite == favorite)
                    continue;
                _db.SetFavorite(t.Id, favorite);
                t.IsFavorite = favorite;
                changed = true;
            }

            if (changed && CurrentPage == NavPage.Favorites)
                RefreshDisplayedTracks();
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
            var name = RequestTextPrompt?.Invoke("New Playlist", "Playlist name:", "My Playlist");
            if (string.IsNullOrWhiteSpace(name)) return;

            var created = _db.CreatePlaylist(name.Trim());
            Playlists.Add(created);
            SelectedPlaylist = created;
            StatusMessage = $"Created playlist \"{created.Name}\".";
        }

        private void RenamePlaylist(Playlist? playlist)
        {
            if (playlist == null) return;
            var name = RequestTextPrompt?.Invoke("Rename Playlist", "New name:", playlist.Name);
            if (string.IsNullOrWhiteSpace(name)) return;

            _db.RenamePlaylist(playlist.Id, name.Trim());
            playlist.Name = name.Trim();
            OnPropertyChanged(nameof(PageTitle));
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

            foreach (var t in list)
                _db.AddTrackToPlaylist(playlist.Id, t.Id);

            playlist.TrackCount = _db.GetPlaylistTracks(playlist.Id).Count;
            if (SelectedPlaylist?.Id == playlist.Id)
                RefreshSelectedPlaylistTracks();

            StatusMessage = list.Count == 1
                ? $"Added “{list[0].Title}” to {playlist.Name}"
                : $"{list.Count} tracks added to {playlist.Name}";
        }

        public void RemoveTracksFromSelectedPlaylist(IReadOnlyList<Track> tracks)
        {
            if (SelectedPlaylist == null) return;

            var any = false;
            foreach (var t in tracks.Where(t => t != null))
            {
                _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, t.Id);
                any = true;
            }

            if (any)
                RefreshSelectedPlaylistTracks();
        }

        private void RemoveFromSelectedPlaylist(Track? track)
        {
            if (track == null || SelectedPlaylist == null) return;
            _db.RemoveTrackFromPlaylist(SelectedPlaylist.Id, track.Id);
            RefreshSelectedPlaylistTracks();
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
                // The page binds to DisplayedTracks, a separate snapshot of PlaylistTracks.
                var shownIdx = DisplayedTracks.IndexOf(track);
                if (shownIdx >= 0 && target >= 0 && target < DisplayedTracks.Count)
                    DisplayedTracks.Move(shownIdx, target);
                else
                    RefreshDisplayedTracks();
            }
            catch
            {
                RefreshSelectedPlaylistTracks();
            }
        }


    }
}
