using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>
    /// Finds a song or an album on MusicBrainz and lists the releases that hold it. Nothing is applied here;
    /// the caller gets the confirmed release and still asks the user before saving.
    /// </summary>
    public partial class OnlineLookupWindow : Window
    {
        public OnlineRelease? Confirmed { get; private set; }
        public Dictionary<int, string> TrackTitles { get; } = new();
        public string? CoverPath { get; private set; }

        private readonly OnlineMetadataService _service;
        private readonly bool _wantCover;
        private readonly double _durationSeconds;
        private readonly int _trackNumber;
        private readonly string _isrc;
        private readonly string _recordingId;
        private readonly string _releaseId;
        private readonly string _originalSong;
        private readonly string _originalArtist;
        private CancellationTokenSource? _search;
        private CancellationTokenSource? _preview;
        private CancellationTokenSource? _confirm;
        private string _song;
        private string _album;
        private bool _bySong = true;
        private string _source = "MusicBrainz";

        /// <param name="wantCover">False when the track already has cover art, so none is fetched.</param>
        public OnlineLookupWindow(string song, string artist, string album, OnlineMetadataService service, bool wantCover = true,
            double durationSeconds = 0, int trackNumber = 0, string? isrc = null, string? recordingId = null, string? releaseId = null)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _service = service;
            _wantCover = wantCover;
            _durationSeconds = durationSeconds;
            _trackNumber = trackNumber;
            _isrc = isrc ?? string.Empty;
            _recordingId = recordingId ?? string.Empty;
            _releaseId = releaseId ?? string.Empty;
            _originalSong = song;
            _originalArtist = artist;
            _song = song;
            _album = album;
            FieldBox.Text = song;
            ArtistBox.Text = artist;
            SetMode(song.Length > 0);
            SetSource("MusicBrainz");

            Loaded += async (_, _) => await SearchAsync();
            Closed += (_, _) =>
            {
                try { _search?.Cancel(); } catch (ObjectDisposedException) { }
                try { _preview?.Cancel(); } catch (ObjectDisposedException) { }
                try { _confirm?.Cancel(); } catch (ObjectDisposedException) { }
                _search?.Dispose();
                _preview?.Dispose();
                _confirm?.Dispose();
            };
            FieldBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Search_Click(FieldBox, e); };
            ArtistBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Search_Click(ArtistBox, e); };
        }

        private void SetMode(bool bySong)
        {
            // Each box keeps its own text when the user switches between the two searches.
            if (_bySong != bySong)
            {
                if (_bySong) _song = FieldBox.Text; else _album = FieldBox.Text;
                FieldBox.Text = bySong ? _song : _album;
            }
            _bySong = bySong;
            ModeSong.Tag = bySong ? "active" : null;
            ModeAlbum.Tag = bySong ? null : "active";
            FieldLabel.Text = bySong ? "SONG" : "ALBUM";
        }

        private void ModeSong_Click(object sender, RoutedEventArgs e)
        {
            if (_bySong) return;
            SetMode(true);
            Search_Click(sender, e);
        }

        private void ModeAlbum_Click(object sender, RoutedEventArgs e)
        {
            if (!_bySong) return;
            SetMode(false);
            Search_Click(sender, e);
        }

        private void SetSource(string source)
        {
            _source = source;
            SourceMb.Tag = source == "MusicBrainz" ? "active" : null;
            SourceItunes.Tag = source == "iTunes" ? "active" : null;
            SourceYt.Tag = source == "YouTube Music" ? "active" : null;
        }

        private void SourceMb_Click(object sender, RoutedEventArgs e) { SetSource("MusicBrainz"); Search_Click(sender, e); }
        private void SourceItunes_Click(object sender, RoutedEventArgs e) { SetSource("iTunes"); Search_Click(sender, e); }
        private void SourceYt_Click(object sender, RoutedEventArgs e) { SetSource("YouTube Music"); Search_Click(sender, e); }

        private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

        private async Task SearchAsync()
        {
            var text = FieldBox.Text.Trim();
            var artist = ArtistBox.Text.Trim();
            if (text.Length == 0 || text == "Unknown Album" || text == "Unknown Title")
            {
                ShowMessage(_bySong ? "Enter a song name to search for." : "Enter an album name to search for.");
                return;
            }

            _search?.Cancel();
            _search = new CancellationTokenSource();
            var token = _search.Token;

            ShowMessage($"Searching {_source}…");
            try
            {
                // Stored IDs only count while the boxes still name this file's song; an edited search is a new question.
                var unchanged = string.Equals(text, _originalSong.Trim(), StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(artist, _originalArtist.Trim(), StringComparison.OrdinalIgnoreCase);
                var bySong = new OnlineSongLookup
                {
                    Title = text,
                    Artist = artist,
                    Album = _album,
                    DurationSeconds = _durationSeconds,
                    TrackNumber = _trackNumber,
                    Isrc = unchanged ? _isrc : string.Empty,
                    RecordingId = unchanged ? _recordingId : string.Empty,
                    ReleaseId = unchanged ? _releaseId : string.Empty
                };
                var list = _bySong
                    ? _source switch
                    {
                        "iTunes" => await _service.FindSongITunesAsync(bySong, token),
                        "YouTube Music" => await _service.FindSongYouTubeAsync(bySong, token),
                        _ => await _service.FindSongAsync(bySong, token)
                    }
                    : _source switch
                    {
                        "iTunes" => await _service.FindAlbumITunesAsync(text, artist, token),
                        "YouTube Music" => await _service.FindAlbumYouTubeAsync(text, artist, token),
                        _ => await _service.FindAlbumAsync(text, artist, token)
                    };
                if (token.IsCancellationRequested) return;

                // Several editions of one album are one choice.
                ShowResults(list.GroupBy(r => r.Title + r.Artist, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList());
                if (list.Count == 0)
                    ShowMessage(_bySong
                        ? $"Nothing matched on {_source}. Try another spelling of the song or the artist."
                        : $"Nothing matched on {_source}. Try a shorter or differently spelled album name.");
            }
            catch (OnlineLookupFailed ex)
            {
                if (!token.IsCancellationRequested) ShowMessage(ex.Message);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested) ShowMessage("The lookup did not work this time. Try again in a minute.");
            }
        }

        private void ShowMessage(string message)
        {
            Releases.Visibility = Visibility.Collapsed;
            Status.Visibility = Visibility.Visible;
            Status.Text = message;
            ConfirmButton.IsEnabled = false;
        }

        internal void ShowResults(IReadOnlyList<OnlineRelease> list, bool selectFirst = true)
        {
            if (list.Count == 0) return;
            Releases.ItemsSource = list;
            Releases.Visibility = Visibility.Visible;
            Status.Visibility = Visibility.Collapsed;
            if (selectFirst)
                Releases.SelectedIndex = 0;
            ConfirmButton.IsEnabled = true;
        }

        private async void Releases_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease release)
                return;

            _preview?.Cancel();
            _preview = new CancellationTokenSource();
            var token = _preview.Token;

            TrackPreview.Text = "Loading track list…";
            try
            {
                var tracks = await _service.GetTracksAsync(release, token);
                if (token.IsCancellationRequested || !ReferenceEquals(Releases.SelectedItem, release))
                    return;
                TrackTitles.Clear();
                foreach (var t in tracks)
                    TrackTitles[t.Number] = t.Title;

                var head = release.TrackNumber > 0 && tracks.Count > 0 ? $"The song is track {release.TrackNumber} of {tracks.Count}.\n\n" : string.Empty;
                TrackPreview.Text = tracks.Count == 0
                    ? "No track list is available for this release."
                    : head + string.Join("\n", tracks.Take(12).Select((t, i) => $"{t.Number}. {t.Title}")) + (tracks.Count > 12 ? $"\n… {tracks.Count - 12} more" : string.Empty);
            }
            catch (OperationCanceledException)
            {
            }
            catch (OnlineLookupFailed ex)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(Releases.SelectedItem, release))
                    TrackPreview.Text = ex.Message;
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(Releases.SelectedItem, release))
                    TrackPreview.Text = "The track list could not be loaded. The release can still be used.";
            }
        }

        private void Releases_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease || !ConfirmButton.IsEnabled)
                return;
            if (AppMenus.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) == null)
                return;
            e.Handled = true;
            Confirm_Click(sender, e);
        }

        private async void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease release) return;

            if (!_wantCover)
            {
                Confirmed = release;
                DialogResult = true;
                Close();
                return;
            }

            ConfirmButton.IsEnabled = false;
            ConfirmButton.Content = "Fetching cover…";
            try
            {
                // The download is cancellable: closing the window must not leave it running
                // while the caller disposes the shared HTTP client.
                _confirm?.Dispose();
                _confirm = new CancellationTokenSource();
                CoverPath = await _service.DownloadCoverAsync(release, release.Artist + " - " + release.Title, _confirm.Token);
            }
            catch (Exception)
            {
                CoverPath = null;
            }

            if (!IsLoaded)
                return;

            Confirmed = release;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Cancel_Click(sender, e);
        }
    }
}
