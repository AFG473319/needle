using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.Services;

namespace Needle.Views
{
    /// <summary>
    /// The library pass: asks MusicBrainz about a list of songs, shows the progress, then every match in a list
    /// where nothing is kept until the user ticks it and presses Apply.
    /// </summary>
    public partial class OnlineFixWindow : Window
    {
        // At most three requests in flight; the service still starts them one second apart.
        private const int InFlight = 3;
        private const double SecondsPerSong = 1.4;

        private readonly List<OnlineFixItem> _items;
        private readonly OnlineMetadataService _service;
        private readonly Dictionary<OnlineFixItem, List<OnlineRelease>> _foundByItem = new();
        private CancellationTokenSource? _stop;
        private Task _activePass = Task.CompletedTask;
        private bool _fallbackRunning;
        private bool _fallbackTried;
        private readonly string _intro;
        private string _source = "MusicBrainz";
        private List<OnlineFixItem> _sorted = new();

        private int Done => _items.Count(i => i.State != OnlineFixState.Waiting);
        private int Matched => _items.Count(i => i.State == OnlineFixState.Found);

        public OnlineFixWindow(string intro, IReadOnlyList<OnlineFixItem> items, OnlineMetadataService service)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            _items = items.ToList();
            _service = service;
            foreach (var item in _items)
                item.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(OnlineFixItem.Checked)) UpdateApply(); };

            _intro = intro;
            SetSource("MusicBrainz");
            var minutes = Math.Max(1, (int)Math.Round(_items.Count * SecondsPerSong / 60.0, MidpointRounding.AwayFromZero));
            TimeFact.Text = $"{_items.Count} song" + (_items.Count == 1 ? "" : "s") + $", about {minutes} minute" + (minutes == 1 ? "" : "s") + ", one request per second.";
            TotalText.Text = "of " + _items.Count + " song" + (_items.Count == 1 ? "" : "s");
            Closed += (_, _) => _stop?.Cancel();
        }

        private void SetSource(string source)
        {
            _source = source;
            SourceMb.Tag = source == "MusicBrainz" ? "active" : null;
            SourceItunes.Tag = source == "iTunes" ? "active" : null;
            SourceYt.Tag = source == "YouTube Music" ? "active" : null;
            SourceRunMb.Tag = source == "MusicBrainz" ? "active" : null;
            SourceRunItunes.Tag = source == "iTunes" ? "active" : null;
            SourceRunYt.Tag = source == "YouTube Music" ? "active" : null;
            IntroText.Text = _intro + source switch
            {
                "iTunes" => " Needle asks iTunes about each one by its title and artist, checked against its length and track number, then shows every match for you to review.",
                "YouTube Music" => " Needle asks YouTube Music about each one by its title and artist, checked against its length, then shows every match for you to review.",
                _ => " Needle asks MusicBrainz about each one by its title and artist, checked against its length, track number, album and any IDs stored in the file, then shows every match for you to review."
            };
        }

        private void SourceMb_Click(object sender, RoutedEventArgs e) => SetSource("MusicBrainz");
        private void SourceItunes_Click(object sender, RoutedEventArgs e) => SetSource("iTunes");
        private void SourceYt_Click(object sender, RoutedEventArgs e) => SetSource("YouTube Music");

        private CancellationTokenSource NewStop()
        {
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            return _stop;
        }

        /// <summary>Lets the owner dispose its HTTP client only after a cancelled pass has ended.</summary>
        public async Task WaitForActivePassAsync()
        {
            try { await _activePass; } catch { }
        }

        internal void ShowStep(int step)
        {
            IntroPanel.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
            RunPanel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
            ReviewPanel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Start_Click(object sender, RoutedEventArgs e)
            => _activePass = RunLookupAsync();

        private async Task RunLookupAsync()
        {
            try
            {
            var stop = NewStop();
            var token = stop.Token;
            ShowStep(1);
            ShowProgress(string.Empty, stopped: false);

            var banner = string.Empty;
            _foundByItem.Clear();
            var foundByItem = _foundByItem;
            var queue = new Queue<OnlineFixItem>(_items);
            var flying = new List<(OnlineFixItem Item, Task<List<OnlineRelease>> Lookup, int Attempts)>();

            while (queue.Count > 0 || flying.Count > 0)
            {
                while (queue.Count > 0 && flying.Count < InFlight)
                {
                    var next = queue.Dequeue();
                    flying.Add((next, _service.FindSongBySourceAsync(_source, next.Lookup(), token), 0));
                }

                var finished = await Task.WhenAny(flying.Select(f => f.Lookup));
                var current = flying.First(f => f.Lookup == finished);
                flying.Remove(current);

                var found = new List<OnlineRelease>();
                try
                {
                    found = await finished;
                }
                catch (OnlineLookupFailed ex) when (!ex.Offline && current.Attempts < 2)
                {
                    // MusicBrainz was busy; the song goes back in line instead of being reported missing.
                    flying.Add((current.Item, _service.FindSongBySourceAsync(_source, current.Item.Lookup(), token), current.Attempts + 1));
                    continue;
                }
                catch (OnlineLookupFailed ex) when (ex.Offline)
                {
                    banner = "The connection was lost along the way. The matches found so far are shown below; run the lookup again later for the rest.";
                    stop.Cancel();
                    break;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    current.Item.SetResult(null, OnlineFixState.Failed);
                }

                if (current.Item.State == OnlineFixState.Waiting)
                {
                    foundByItem[current.Item] = found;
                    var best = found.FirstOrDefault(r => r.SameTake && r.SameArtist) ?? found.FirstOrDefault();
                    if (best == null)
                        current.Item.SetResult(null, OnlineFixState.NotFound);
                    else
                        current.Item.SetResult(best, Certain(best, current.Item) ? OnlineFixState.Found : OnlineFixState.Possible);
                }

                ShowProgress(current.Item.Title + "  ·  " + current.Item.Artist, stopped: false);
            }

            if (!token.IsCancellationRequested)
            {
                ShowProgress("Checking songs that belong together…", stopped: false);
                await AlbumConsistencyAsync(foundByItem, token);
            }

            foreach (var item in _items.Where(i => i.State == OnlineFixState.Waiting))
                item.SetResult(null, OnlineFixState.Skipped);
            ShowReview(banner);
            }
            catch (Exception)
            {
                try { ShowReview(string.Empty); } catch { }
            }
        }

        /// <summary>
        /// Songs from one folder by one singer usually belong to one release. When several of them
        /// independently point at the same release, verify each against that release's track list
        /// (title or recording ID, plus length) and use the release they agree on.
        /// </summary>
        private async Task AlbumConsistencyAsync(Dictionary<OnlineFixItem, List<OnlineRelease>> foundByItem, CancellationToken token)
        {
            var groups = _items
                .Where(i => i.FolderPath.Length > 0)
                .GroupBy(i => i.FolderPath.TrimEnd('\\', '/') + "\n" + ArtistNames.Lead(i.Artist), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= 2);

            foreach (var group in groups)
            {
                if (token.IsCancellationRequested)
                    return;

                var tally = new Dictionary<string, (int Count, int Points, OnlineRelease Release)>(StringComparer.OrdinalIgnoreCase);
                var withCandidates = 0;
                foreach (var item in group)
                {
                    if (!foundByItem.TryGetValue(item, out var found))
                        continue;
                    var candidate = found.FirstOrDefault(r => Certain(r, item))
                                    ?? found.FirstOrDefault(r => r.SameTake && r.SameArtist);
                    if (candidate == null)
                        continue;
                    withCandidates++;
                    if (tally.TryGetValue(candidate.Id, out var held))
                        tally[candidate.Id] = (held.Count + 1, held.Points + candidate.RankPoints, held.Release);
                    else
                        tally[candidate.Id] = (1, candidate.RankPoints, candidate);
                }
                if (tally.Count == 0)
                    continue;

                var winner = tally.Values.OrderByDescending(v => v.Count).ThenByDescending(v => v.Points).First();
                if (winner.Count < 2 || winner.Count * 2 < withCandidates)
                    continue;

                List<OnlineTrack> tracks;
                try { tracks = await _service.GetTracksAsync(winner.Release, token); }
                catch { continue; }
                if (tracks.Count == 0)
                    continue;

                foreach (var item in group)
                {
                    var onRelease = tracks.FirstOrDefault(t => item.RecordingId.Length > 0
                                        && string.Equals(t.RecordingId, item.RecordingId, StringComparison.OrdinalIgnoreCase))
                                    ?? tracks.FirstOrDefault(t => OnlineMetadataService.SongTitlesMatch(t.Title, item.Title));
                    if (onRelease == null)
                        continue;

                    var diff = DiffSeconds(item.DurationSeconds, onRelease.LengthMs);
                    if (diff > 15)
                        continue;

                    var basis = foundByItem.TryGetValue(item, out var found)
                        ? found.FirstOrDefault(r => string.Equals(r.Id, winner.Release.Id, StringComparison.OrdinalIgnoreCase)) ?? winner.Release
                        : winner.Release;
                    var refined = new OnlineRelease
                    {
                        Id = basis.Id,
                        Title = basis.Title,
                        Artist = basis.Artist,
                        Date = basis.Date,
                        Country = basis.Country,
                        TrackCount = basis.TrackCount,
                        TrackNumber = onRelease.Number,
                        Kind = basis.Kind,
                        SameTake = true,
                        SameArtist = basis.SameArtist,
                        SameAlbum = basis.SameAlbum,
                        Status = basis.Status,
                        Score = basis.Score,
                        // Keep the source and its direct cover address: resetting them would
                        // send an iTunes/YouTube ID to the Cover Art Archive and lose the art.
                        Source = basis.Source,
                        CoverUrl = basis.CoverUrl,
                        RecordingLengthMs = onRelease.LengthMs > 0 ? onRelease.LengthMs : basis.RecordingLengthMs,
                        DurationDiffSeconds = diff >= 0 ? diff : basis.DurationDiffSeconds,
                        ExactId = basis.ExactId,
                        RankPoints = basis.RankPoints
                    };
                    item.SetResult(refined, Certain(refined, item) ? OnlineFixState.Found : OnlineFixState.Possible);
                }
            }
        }

        private static bool Certain(OnlineRelease release, OnlineFixItem item)
        {
            if (!release.SameTake || release.DurationDiffSeconds > 10)
                return false;
            if (!release.ExactId && item.TrackNumber > 0 && release.TrackNumber > 0 && release.TrackNumber != item.TrackNumber)
                return false;
            return release.SameArtist || release.ExactId;
        }

        private static int DiffSeconds(double localSeconds, int lengthMs)
            => localSeconds > 0 && lengthMs > 0
                ? (int)Math.Round(Math.Abs(localSeconds - lengthMs / 1000.0))
                : -1;

        internal void ShowProgress(string song, bool stopped)
        {
            var done = Done;
            var left = Math.Max(0, (_items.Count - done) * SecondsPerSong / 60.0);
            var minutes = Math.Round(left);
            CountText.Text = done.ToString();
            SongText.Text = stopped ? "Stopped." : song;
            NoteText.Text = $"{Matched} matched so far"
                            + (stopped ? $"  ·  {_items.Count - done} not checked" : left >= 0.5 ? $"  ·  about {minutes} minute" + (minutes == 1 ? "" : "s") + " left" : string.Empty);
            SizeBar();
        }

        // The fill is a share of the track, so it keeps its proportions at any window width.
        private void SizeBar(object? sender = null, SizeChangedEventArgs e = null!)
        {
            var share = Math.Max(0, Math.Min(1, (double)Done / Math.Max(1, _items.Count)));
            Bar.Width = Math.Max(0, Track.ActualWidth * share);
        }

        internal void ShowReview(string banner)
        {
            ShowStep(2);
            RenderReview(banner);
        }

        private void RenderReview(string banner)
        {
            var possible = _items.Count(i => i.State == OnlineFixState.Possible);
            var missing = _items.Count(i => i.State != OnlineFixState.Found && i.State != OnlineFixState.Possible);
            var eligible = _items.Count(i => i.State is OnlineFixState.NotFound or OnlineFixState.Possible);
            ReviewText.Text = "Needle fills in a missing artist, corrects an existing album tag, and adds cover art where a track has none. It never invents album tags for singles. " +
                              $"{Matched} matched, {possible} need a look, {missing} found nothing.";
            Banner.Visibility = banner.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            BannerText.Text = banner;
            TickPossibleButton.Visibility = possible > 0 ? Visibility.Visible : Visibility.Collapsed;
            FallbackButton.Visibility = !_fallbackTried && eligible > 0 ? Visibility.Visible : Visibility.Collapsed;

            _sorted = _items.OrderByDescending(i => i.State == OnlineFixState.Found)
                            .ThenByDescending(i => i.State == OnlineFixState.Possible)
                            .ThenBy(i => i.State == OnlineFixState.NotFound ? 0 : 1)
                            .ToList();
            ApplyFilter();
            UpdateApply();
        }

        /// <summary>Shows all rows, only the matches, or only the songs that found nothing.</summary>
        private void ApplyFilter()
        {
            if (Rows == null || _sorted == null)
                return;
            IEnumerable<OnlineFixItem> view = _sorted;
            switch (FilterBox?.SelectedIndex ?? 0)
            {
                case 1:
                    view = view.Where(i => i.State is OnlineFixState.Found or OnlineFixState.Possible);
                    break;
                case 2:
                    view = view.Where(i => i.State is not (OnlineFixState.Found or OnlineFixState.Possible));
                    break;
            }
            Rows.ItemsSource = view.ToList();
        }

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        /// <summary>A click anywhere on a review row ticks or clears it, not only the small box.</summary>
        private void Rows_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) != null
                || AppMenus.FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null)
                return;
            if (AppMenus.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not OnlineFixItem item
                || !item.CanTick)
                return;
            item.Checked = !item.Checked;
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items.Where(i => i.CanTick))
                item.Checked = true;
            UpdateApply();
        }

        private void DeselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items.Where(i => i.Checked))
                item.Checked = false;
            UpdateApply();
        }

        /// <summary>
        /// Second chance for songs with no certain match yet: iTunes first (stable, no key),
        /// then YouTube Music when iTunes has no certain match. Runs only on this explicit press,
        /// one song at a time through the shared one-request-per-second gate.
        /// </summary>
        private void Fallback_Click(object sender, RoutedEventArgs e)
            => _activePass = RunFallbackAsync();

        private async Task RunFallbackAsync()
        {
            _fallbackRunning = true;
            try
            {
            _fallbackTried = true;
            FallbackButton.IsEnabled = false;
            FallbackButton.Content = "Trying iTunes & YouTube Music…";
            var stop = NewStop();
            var token = stop.Token;
            var banner = string.Empty;
            var gained = 0;

            foreach (var item in _items.Where(i => i.State is OnlineFixState.NotFound or OnlineFixState.Possible).ToList())
            {
                if (token.IsCancellationRequested)
                    break;

                var found = new List<OnlineRelease>();
                try
                {
                    found = await _service.FindSongITunesAsync(item.Lookup(), token);
                }
                catch (OnlineLookupFailed ex) when (ex.Offline)
                {
                    banner = "The connection was lost during the iTunes and YouTube Music pass. Matches found so far are shown below.";
                    break;
                }
                catch (Exception)
                {
                }

                var best = PickBest(found, item);
                if (best == null || !Certain(best, item))
                {
                    try
                    {
                        var youTube = await _service.FindSongYouTubeAsync(item.Lookup(), token);
                        found = found.Concat(youTube).ToList();
                        best = PickBest(found, item);
                    }
                    catch (OnlineLookupFailed ex) when (ex.Offline)
                    {
                        banner = "The connection was lost during the iTunes and YouTube Music pass. Matches found so far are shown below.";
                        break; // stop the whole pass; further requests would fail offline too
                    }
                    catch (Exception)
                    {
                    }
                }

                _foundByItem[item] = _foundByItem.TryGetValue(item, out var previous)
                    ? previous.Concat(found).GroupBy(r => r.Source + ":" + r.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList()
                    : found;
                if (best == null)
                    continue;
                // A shaky match keeps its place unless the fallback is certain.
                if (item.State == OnlineFixState.Possible && !Certain(best, item))
                    continue;
                gained++;
                item.SetResult(best, Certain(best, item) ? OnlineFixState.Found : OnlineFixState.Possible);
                UpdateApply();
            }

            if (!token.IsCancellationRequested)
                await AlbumConsistencyAsync(_foundByItem, token);

            RenderReview(banner.Length > 0 ? banner : gained == 0
                ? "iTunes and YouTube Music found nothing more for the remaining songs."
                : $"iTunes and YouTube Music matched {gained} more song{(gained == 1 ? "" : "s")}.");
            }
            catch (Exception)
            {
                try { RenderReview(string.Empty); } catch { }
            }
            finally
            {
                _fallbackRunning = false;
            }
        }

        private static OnlineRelease? PickBest(List<OnlineRelease> found, OnlineFixItem item)
            => found.FirstOrDefault(r => Certain(r, item))
               ?? found.FirstOrDefault(r => r.SameTake && r.SameArtist)
               ?? found.FirstOrDefault();

        private void UpdateApply()
        {
            var count = _items.Count(i => i.Checked);
            SummaryText.Text = count == 0
                ? "Nothing is ticked, so nothing will change."
                : $"Tag details will be filled in for {count} song" + (count == 1 ? "." : "s.");
            ApplyButton.Content = $"Apply {count} change" + (count == 1 ? "" : "s");
            ApplyButton.IsEnabled = count > 0;
        }

        private void TickPossible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items.Where(i => i.State == OnlineFixState.Possible))
                item.Checked = true;
            UpdateApply();
        }

        private void Stop_Click(object sender, RoutedEventArgs e) => _stop?.Cancel();

        /// <summary>Raised on Apply while the window is still open, so the caller can save before it closes.</summary>
        public event EventHandler? ApplyRequested;

        public bool WriteToFiles => WriteFilesBox.IsChecked == true;

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            try { ApplyRequested?.Invoke(this, EventArgs.Empty); } catch { }
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            // While either pass runs, Esc stops it and shows what was found instead of
            // closing the window and throwing the work away.
            if ((RunPanel.Visibility == Visibility.Visible || _fallbackRunning)
                && _stop != null && !_stop.IsCancellationRequested)
                _stop.Cancel();
            else
                Cancel_Click(sender, e);
        }
    }
}
