using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>Preview and confirm: lists MusicBrainz releases for an album and applies the chosen one only on confirm.</summary>
    public partial class OnlineLookupWindow : Window
    {
        public OnlineRelease? Confirmed { get; private set; }
        public Dictionary<int, string> TrackTitles { get; } = new();
        public string? CoverPath { get; private set; }

        private readonly OnlineMetadataService _service;
        private CancellationTokenSource? _search;

        public OnlineLookupWindow(string artist, string album, OnlineMetadataService service)
        {
            InitializeComponent();
            _service = service;
            AlbumBox.Text = album;
            Loaded += async (_, _) => await SearchAsync();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

        private async System.Threading.Tasks.Task SearchAsync()
        {
            var album = AlbumBox.Text.Trim();
            if (album.Length == 0 || album == "Unknown Album")
            {
                Status.Text = "Enter an album name to search for.";
                return;
            }

            _search?.Cancel();
            _search = new CancellationTokenSource();
            var token = _search.Token;

            Releases.Visibility = Visibility.Collapsed;
            Status.Visibility = Visibility.Visible;
            Status.Text = "Searching MusicBrainz…";
            ConfirmButton.IsEnabled = false;

            try
            {
                // The album is searched on its own; the artist only ranks the results.
                var list = await _service.FindReleasesAsync(album, string.Empty);
                if (token.IsCancellationRequested) return;

                if (list.Count == 0)
                {
                    Status.Text = "Nothing matched on MusicBrainz.\nTry a shorter or differently spelled album name.";
                    return;
                }

                Releases.ItemsSource = list;
                Releases.Visibility = Visibility.Visible;
                Status.Visibility = Visibility.Collapsed;
                Releases.SelectedIndex = 0;
            }
            catch (OnlineLookupFailed ex)
            {
                Status.Text = ex.Message;
            }
            catch (Exception)
            {
                Status.Text = "The lookup did not work this time. Try again in a minute.";
            }
        }

        private async void Releases_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease release)
                return;

            TrackPreview.Text = "Loading track list…";
            try
            {
                var tracks = await _service.GetTracksAsync(release.Id);
                TrackTitles.Clear();
                foreach (var t in tracks)
                    TrackTitles[t.Number] = t.Title;
                TrackPreview.Text = tracks.Count == 0
                    ? "No track list is available for this release."
                    : string.Join("\n", tracks.Take(12).Select((t, i) => $"{t.Number}. {t.Title}")) + (tracks.Count > 12 ? $"\n… {tracks.Count - 12} more" : "");
                ConfirmButton.IsEnabled = true;
            }
            catch (OnlineLookupFailed ex)
            {
                TrackPreview.Text = ex.Message;
                ConfirmButton.IsEnabled = true;
            }
        }

        private async void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease release) return;

            ConfirmButton.IsEnabled = false;
            ConfirmButton.Content = "Fetching cover…";
            try
            {
                CoverPath = await _service.DownloadCoverAsync(release.Id, release.Artist + " - " + release.Title);
            }
            catch (Exception)
            {
                CoverPath = null;
            }

            Confirmed = release;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
