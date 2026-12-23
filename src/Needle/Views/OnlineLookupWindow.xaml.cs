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
    /// <summary>One row in the release track list. Matching song is pre-selected; the user can pick another.</summary>
    public sealed class LookupTrackRow
    {
        public int Number { get; init; }
        public string Title { get; init; } = string.Empty;
        public string LengthText { get; init; } = string.Empty;
        public bool IsMatch { get; init; }
    }

    /// <summary>
    /// Finds a song or an album on the chosen source and lists the releases that hold it. Nothing is applied here;
    /// the caller gets the confirmed release and track choice and still asks the user before saving.
    /// </summary>
    public partial class OnlineLookupWindow : Window
    {
        public OnlineRelease? Confirmed { get; private set; }
        public string? ConfirmedTrackTitle { get; private set; }
        public int ConfirmedTrackNumber { get; private set; }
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

            // Prefill with clean song/artist terms so a raw download name like
            // "Little Mix - Black Magic [id]" does not poison the first search.
            var pair = MetadataCleanerService.CleanArtistAndTitle(song, artist);
            _originalSong = pair.Title;
            _originalArtist = pair.Artist;
            _song = pair.Title;
            _album = album;
            FieldBox.Text = pair.Title;
            ArtistBox.Text = pair.Artist;
            SetMode(pair.Title.Length > 0);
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

                // Keep every edition returned (standard, deluxe, singles, compilations); the service already de-duplicates by id.
                ShowResults(list);
                if (list.Count == 0)
                    ShowMessage(_bySong
                        ? $"Nothing matched on {_source}. Try another spelling of the song or the singer."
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
            _preview?.Cancel();
            Releases.ItemsSource = null;
            Releases.Visibility = Visibility.Collapsed;
            Status.Visibility = Visibility.Visible;
            Status.Text = message;
            ResultCount.Text = string.Empty;
            ConfirmButton.IsEnabled = false;
            ClearTrackPane("Track lists will appear here once a release is selected.");
        }

        private void ClearTrackPane(string hint)
        {
            TrackList.ItemsSource = null;
            TrackTitles.Clear();
            TrackCountLabel.Text = string.Empty;
            PreviewTitle.Text = "Release details";
            PreviewSubtitle.Text = string.Empty;
            TrackHint.Text = hint;
            TrackStatus.Text = hint;
            TrackStatus.Visibility = Visibility.Visible;
        }

        internal void ShowResults(IReadOnlyList<OnlineRelease> list, bool selectFirst = true)
        {
            Releases.ItemsSource = list;
            ResultCount.Text = list.Count == 1 ? "1 release" : $"{list.Count} releases";
            if (list.Count == 0)
            {
                Releases.Visibility = Visibility.Collapsed;
                Status.Visibility = Visibility.Visible;
                ConfirmButton.IsEnabled = false;
                return;
            }

            Releases.Visibility = Visibility.Visible;
            Status.Visibility = Visibility.Collapsed;
            ConfirmButton.IsEnabled = false;
            if (selectFirst)
                Releases.SelectedIndex = 0;
            else
                ClearTrackPane("Choose a release on the left to see its tracks.");
        }

        private async void Releases_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _preview?.Cancel();
            if (Releases.SelectedItem is not OnlineRelease release)
            {
                ConfirmButton.IsEnabled = false;
                return;
            }

            PreviewTitle.Text = release.Title;
            PreviewSubtitle.Text = string.Join("  ·  ", new[] { release.Artist, release.Year, release.Source }.Where(s => !string.IsNullOrWhiteSpace(s)));
            TrackCountLabel.Text = release.TrackCount > 0 ? $"{release.TrackCount} tracks" : string.Empty;
            TrackList.ItemsSource = null;
            TrackHint.Text = "Loading track list…";
            TrackStatus.Text = "Loading track list…";
            TrackStatus.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;

            if (_offlineTracksForCheck != null)
            {
                ShowTrackList(release, _offlineTracksForCheck);
                return;
            }

            _preview = new CancellationTokenSource();
            var token = _preview.Token;
            try
            {
                var tracks = await _service.GetTracksAsync(release, token);
                if (token.IsCancellationRequested || !ReferenceEquals(Releases.SelectedItem, release) || !IsLoaded)
                    return;
                ShowTrackList(release, tracks);
            }
            catch (OperationCanceledException)
            {
            }
            catch (OnlineLookupFailed ex)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(Releases.SelectedItem, release))
                {
                    TrackHint.Text = "The track list could not be loaded.";
                    TrackStatus.Text = ex.Message;
                    TrackStatus.Visibility = Visibility.Visible;
                    ConfirmButton.IsEnabled = true;
                }
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested && ReferenceEquals(Releases.SelectedItem, release))
                {
                    TrackHint.Text = "The track list could not be loaded.";
                    TrackStatus.Text = "The track list could not be loaded. The release can still be used.";
                    TrackStatus.Visibility = Visibility.Visible;
                    ConfirmButton.IsEnabled = true;
                }
            }
        }

        private IReadOnlyList<OnlineTrack>? _offlineTracksForCheck;

        /// <summary>Off-screen preview only: supplies tracks locally so preview selection never hits the network.</summary>
        internal void SetOfflineTracksForCheck(IReadOnlyList<OnlineTrack> tracks) => _offlineTracksForCheck = tracks;

        /// <summary>Populates the right-hand track list, pre-selecting this song's track when known.
        /// Internal so off-screen preview tooling can fill sample tracks without network access.</summary>
        internal void ShowTrackList(OnlineRelease release, IReadOnlyList<OnlineTrack> tracks)
        {
            TrackTitles.Clear();
            foreach (var t in tracks)
                TrackTitles[t.Number] = t.Title;

            TrackCountLabel.Text = tracks.Count == 0 ? string.Empty : $"{tracks.Count} track{(tracks.Count == 1 ? "" : "s")}";
            OnlineTrack? match = null;
            if (_bySong)
            {
                var wanted = MetadataCleanerService.StripVideoAndNoise(FieldBox.Text);
                if (release.TrackNumber > 0)
                    match = tracks.FirstOrDefault(t => t.Number == release.TrackNumber);
                if (match == null && wanted.Length > 0)
                    match = tracks.FirstOrDefault(t => OnlineMetadataService.SongTitlesMatch(t.Title, wanted));
            }

            var rows = tracks.Select(t => new LookupTrackRow
            {
                Number = t.Number,
                Title = t.Title,
                LengthText = FormatLength(t.LengthMs),
                IsMatch = match != null && ReferenceEquals(t, match)
            }).ToList();

            TrackList.ItemsSource = rows;
            TrackStatus.Text = "No track list is available for this release.";
            TrackStatus.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (match != null)
            {
                TrackHint.Text = $"This song is track {match.Number} of {tracks.Count}. Click another track to use its title instead.";
                var selected = rows.FirstOrDefault(r => r.Number == match.Number && r.Title == match.Title);
                if (selected != null)
                {
                    TrackList.SelectedItem = selected;
                    TrackList.UpdateLayout();
                    TrackList.ScrollIntoView(selected);
                }
            }
            else if (tracks.Count > 0)
            {
                TrackHint.Text = "Select the song on this release to fill in its exact title.";
            }
            else
            {
                TrackHint.Text = "The release can still be used for the album name and cover.";
            }

            ConfirmButton.IsEnabled = true;
        }

        private static string FormatLength(int lengthMs)
        {
            if (lengthMs <= 0) return string.Empty;
            var ts = TimeSpan.FromMilliseconds(lengthMs);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes}:{ts.Seconds:D2}";
        }

        private async void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (Releases.SelectedItem is not OnlineRelease release) return;

            var chosenTrack = TrackList.SelectedItem as LookupTrackRow;
            ConfirmedTrackTitle = chosenTrack?.Title;
            ConfirmedTrackNumber = chosenTrack?.Number ?? 0;
            if (ConfirmedTrackTitle == null && release.TrackNumber > 0 && TrackTitles.TryGetValue(release.TrackNumber, out var numbered))
            {
                ConfirmedTrackTitle = numbered;
                ConfirmedTrackNumber = release.TrackNumber;
            }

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
