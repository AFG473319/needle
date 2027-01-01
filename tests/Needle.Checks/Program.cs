using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Needle.Models;
using Needle.Services;

namespace Needle.Checks
{
    // Fast, dependency-free checks for the pure services and the SQLite layer.
    // Runs against a throwaway database in a temp folder; never touches the real library.
    internal static partial class Program
    {
        private static int _failures;

        [System.STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--render-dialogs")
                return DialogPreview.Render(args[1]);

            var tempRoot = Path.Combine(Path.GetTempPath(), "needle-checks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                DatabaseChecks(tempRoot);
                ScannerChecks(tempRoot);
                QueueChecks();
                LyricsChecks(tempRoot);
                CleanerChecks();
                OnlineFixChecks();
                LoudnessChecks(tempRoot);
                DownloadChecks();
                DownloadThumbnailChecks();
                CookieChecks(tempRoot);
                FileEditorChecks(tempRoot);
                RegressionChecks(tempRoot);
                AudioPrefetchChecks(tempRoot);
                LimiterChecks();
                BackgroundPriorityChecks();
                SleepTimerChecks();
                ThemeChecks(tempRoot);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL: unexpected exception: {ex}");
                _failures++;
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }

            Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECK(S) FAILED");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string name)
        {
            Console.WriteLine($"{(condition ? "PASS" : "FAIL")}: {name}");
            if (!condition)
                _failures++;
        }

        private static Track MakeTrack(string folder, string name, double durationSeconds = 180)
            => new Track
            {
                FilePath = Path.Combine(folder, name),
                Title = Path.GetFileNameWithoutExtension(name),
                Artist = "Artist",
                Album = "Album",
                FolderPath = folder,
                DurationSeconds = durationSeconds,
                FileSize = 1000,
                LastModifiedUtc = DateTime.UtcNow,
                DateAddedUtc = DateTime.UtcNow
            };

        private static void DatabaseChecks(string tempRoot)
        {
            var dbPath = Path.Combine(tempRoot, "checks.db");
            var db = new DatabaseService(dbPath);

            using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version;";
                Check(Convert.ToInt32(cmd.ExecuteScalar()) == 4, "schema version stamped");
            }

            var folder = Path.Combine(tempRoot, "music");
            Directory.CreateDirectory(folder);
            var one = MakeTrack(folder, "one.mp3");
            var two = MakeTrack(folder, "two.mp3");
            db.UpsertTracks(new[] { one, two });

            var tracks = db.GetAllTracks();
            Check(tracks.Count == 2, "tracks round-trip through SQLite");
            var first = tracks[0];
            db.SetFavorite(first.Id, true);
            Check(new DatabaseService(dbPath).GetAllTracks().Single(t => t.Id == first.Id).IsFavorite,
                "favorite persists across instances");

            db.SaveSettings(new AppSettings { MusicFolder = folder, Volume = 0.5 });
            var loaded = new DatabaseService(dbPath).LoadSettings();
            Check(loaded.MusicFolder == folder && Math.Abs(loaded.Volume - 0.5) < 0.001,
                "settings save and load atomically");

            db.SaveQueueState(new[] { one.FilePath, two.FilePath }, 1, 42.5, new[] { false, true });
            var queue = new DatabaseService(dbPath).LoadQueueState();
            Check(queue.TrackPaths.Count == 2 && queue.CurrentIndex == 1 && Math.Abs(queue.PositionSeconds - 42.5) < 0.01
                  && queue.ManualIndices.SequenceEqual(new[] { 1 }),
                "queue state and manual picks round-trip");
            db.SaveQueuePosition(0, 7.25);
            var moved = new DatabaseService(dbPath).LoadQueueState();
            Check(moved.TrackPaths.Count == 2 && moved.CurrentIndex == 0 && Math.Abs(moved.PositionSeconds - 7.25) < 0.01,
                "position-only save keeps the queue intact");

            db.SaveOverride(one.FilePath, new DatabaseService.Override("New Title", "New Artist", "New Album"));
            var overrides = new DatabaseService(dbPath).GetOverrides();
            Check(overrides.TryGetValue(one.FilePath, out var o) && o.Title == "New Title",
                "tag override round-trips");

            db.SaveOverride(two.FilePath, new DatabaseService.Override(null, null, null));
            var withNulls = new DatabaseService(dbPath).GetOverrides();
            Check(withNulls.TryGetValue(two.FilePath, out var n) && n.Title == null && n.Artist == null && n.Album == null,
                "null override fields read back as null so untouched tags stay dynamic");

            db.SaveOverride(one.FilePath, new DatabaseService.Override("Keep Title", "Keep Artist", "Keep Album"));
            db.SaveOverride(one.FilePath, new DatabaseService.Override(null, null, "New Album"));
            var partial = new DatabaseService(dbPath).GetOverrides();
            Check(partial.TryGetValue(one.FilePath, out var p) && p.Title == "Keep Title" && p.Artist == "Keep Artist" && p.Album == "New Album",
                "partial override preserves untouched fields");

            var recased = one.FilePath.ToUpperInvariant();
            db.UpdateTrackPathCasing(one.Id, one.FilePath, recased);
            var afterRecase = new DatabaseService(dbPath).GetOverrides();
            Check(afterRecase.TryGetValue(recased, out var r) && r.Title == "Keep Title" && r.Artist == "Keep Artist" && r.Album == "New Album",
                "path recasing preserves null override fields");

            db.DeleteTracksByPaths(new[] { two.FilePath });
            Check(new DatabaseService(dbPath).GetAllTracks().Count == 1,
                "track deletion removes only the requested row");

            var history = new ListeningHistoryService(db);
            history.BeginTrack(first);
            history.Flush();
            var played = db.GetPlayHistory(DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
            Check(played.Count == 0, "below-threshold flush records no play");

            var keptPath = Path.Combine(folder, "sub", "kept.mp3");
            db.SaveQueueState(new[] { keptPath, keptPath }, 1, 12.5);
            db.RemoveTracksUnderFolder(folder, Path.Combine(folder, "sub"));
            var purgedQueue = new DatabaseService(dbPath).LoadQueueState();
            Check(purgedQueue.TrackPaths.Count == 2 && purgedQueue.CurrentIndex == 1
                    && Math.Abs(purgedQueue.PositionSeconds - 12.5) < 0.01,
                "folder purge keeps the queue index on the same duplicate occurrence");
        }

        private static void ScannerChecks(string tempRoot)
        {
            var music = Path.Combine(tempRoot, "scanmusic");
            Directory.CreateDirectory(music);
            var dbPath = Path.Combine(tempRoot, "scan.db");
            var db = new DatabaseService(dbPath);
            var scanner = new LibraryScannerService(db, new ArtworkService(Path.Combine(tempRoot, "artcache")));

            File.WriteAllBytes(Path.Combine(music, "Song.mp3"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(music, "Other.mp3"), new byte[] { 1, 2, 3 });
            scanner.ScanFolderAsync(music).GetAwaiter().GetResult();

            var tracks = db.GetAllTracks();
            Check(tracks.Count == 2, "scanner indexes folder files");
            if (tracks.Count != 2)
                return;

            var song = tracks.First(t => t.FilePath.EndsWith("Song.mp3", StringComparison.OrdinalIgnoreCase));
            db.SetFavorite(song.Id, true);

            var lower = Path.Combine(music, "song.mp3");
            File.Move(song.FilePath, Path.Combine(music, "tmp.mp3"));
            File.Move(Path.Combine(music, "tmp.mp3"), lower);
            scanner.ScanFolderAsync(music).GetAwaiter().GetResult();

            var after = new DatabaseService(dbPath).GetAllTracks();
            var renamed = after.Where(t => string.Equals(Path.GetFileName(t.FilePath), "song.mp3", StringComparison.OrdinalIgnoreCase)).ToList();
            Check(renamed.Count == 1, "case-only rename does not duplicate the track");
            Check(renamed.Count == 1 && renamed[0].IsFavorite, "case-only rename keeps the favorite");
            Check(renamed.Count == 1 && string.Equals(renamed[0].FilePath, lower, StringComparison.Ordinal),
                "case-only rename stores the exact new casing");
            Check(renamed.Count == 1 && renamed[0].Id == song.Id,
                "case-only rename keeps the same track id");

            var keepFolder = Path.Combine(music, "keep");
            Directory.CreateDirectory(keepFolder);
            var kept = MakeTrack(keepFolder, "kept.mp3");
            db.UpsertTracks(new[] { kept });
            var exceptRemoved = db.RemoveTracksUnderFolder(music, keepFolder);
            var remaining = new DatabaseService(dbPath).GetAllTracks();
            Check(exceptRemoved == 2 && remaining.Count == 1
                    && string.Equals(remaining[0].FilePath, kept.FilePath, StringComparison.OrdinalIgnoreCase),
                "folder purge spares the excepted subfolder");

            var removed = db.RemoveTracksUnderFolder(music);
            Check(removed == 1 && new DatabaseService(dbPath).GetAllTracks().Count == 0,
                "folder purge removes its tracks");
        }

        private static void QueueChecks()
        {
            var folder = Path.Combine(Path.GetTempPath(), "needle-checks-music");
            var a = MakeTrack(folder, "a.mp3");
            var b = MakeTrack(folder, "b.mp3");
            var c = MakeTrack(folder, "c.mp3");
            var d = MakeTrack(folder, "d.mp3");
            var f = MakeTrack(folder, "f.mp3");
            var g = MakeTrack(folder, "g.mp3");

            var queue = new QueueService();
            queue.SetQueue(new[] { a, b, c, d }, 0);
            queue.IsShuffle = true;
            queue.SelectIndex(0);

            var firstNext = queue.Next(false);
            Check(firstNext != null && firstNext != a, "shuffle next advances to another track");

            queue.PlayNext(f);
            var afterInsert = queue.Next(false);
            Check(ReferenceEquals(afterInsert, f), "play-next track plays next under shuffle");
            var back = queue.Previous();
            Check(ReferenceEquals(back, firstNext), "shuffle history survives a play-next insert");

            queue.AddToEnd(g);
            var again = queue.Next(false);
            Check(ReferenceEquals(again, f), "shuffle order survives append-to-end");

            queue.RemoveAt(queue.GetTrackPaths().ToList().IndexOf(d.FilePath));
            Check(queue.Items.Count == 5 && queue.CurrentTrack != null, "remove keeps queue usable");

            // Manual picks stay in order and ahead of auto-filled context songs.
            var ordered = new QueueService();
            ordered.SetQueue(new[] { a, b, c, d }, 0);
            ordered.PlayNext(a);
            ordered.PlayNext(b);
            ordered.AddToEnd(c);
            Check(ordered.Items.Skip(1).Select(t => t.FilePath).SequenceEqual(new[] { a.FilePath, b.FilePath, c.FilePath, b.FilePath, c.FilePath, d.FilePath }),
                "repeated Play next and Add to queue keep manual songs in order ahead of auto-queued songs");
            Check(ordered.ManualFlags.SequenceEqual(new[] { false, true, true, true, false, false, false }),
                "manual flags follow songs through inserts");
            ordered.Next(false);
            Check(ReferenceEquals(ordered.Next(false), b) && ReferenceEquals(ordered.Next(false), c),
                "manual songs play in the order they were added");

            var orderedShuffle = new QueueService();
            orderedShuffle.SetQueue(new[] { a, b, c, d }, 0);
            orderedShuffle.IsShuffle = true;
            orderedShuffle.SelectIndex(0);
            orderedShuffle.PlayNext(a);
            orderedShuffle.PlayNext(b);
            orderedShuffle.AddToEnd(c);
            Check(ReferenceEquals(orderedShuffle.Next(false), a)
                  && ReferenceEquals(orderedShuffle.Next(false), b)
                  && ReferenceEquals(orderedShuffle.Next(false), c),
                "manual songs play in order under shuffle too");

            // Removing a track ahead of the shuffle cursor must not skip the next track.
            var q2 = new QueueService();
            q2.SetQueue(new[] { a, b, c, d }, 0);
            q2.IsShuffle = true;
            q2.Next(true);
            var mid = q2.Next(true);
            var back1 = q2.Previous();
            var back0 = q2.Previous();
            q2.Next(true);
            q2.Next(true);
            var suffixBefore = new List<Track>();
            Track? step;
            while ((step = q2.Next(true)) != null)
                suffixBefore.Add(step);
            q2.SelectIndex(q2.GetTrackPaths().ToList().IndexOf(mid!.FilePath));
            q2.RemoveAt(q2.GetTrackPaths().ToList().IndexOf(back0!.FilePath));
            var suffixAfter = new List<Track>();
            while ((step = q2.Next(true)) != null)
                suffixAfter.Add(step);
            Check(suffixBefore.SequenceEqual(suffixAfter) && back1 != null,
                "removing a track ahead of the shuffle cursor keeps the upcoming order");

            // Removing the current track must advance, not replay its successor.
            var q3 = new QueueService();
            q3.SetQueue(new[] { a, b, c, d }, 0);
            q3.IsShuffle = true;
            q3.RepeatMode = RepeatMode.All;
            var playing = q3.Next(true);
            q3.RemoveAt(q3.GetTrackPaths().ToList().IndexOf(playing!.FilePath));
            var successor = q3.CurrentTrack;
            var advanced = q3.Next(true);
            Check(successor != null && advanced != null && !ReferenceEquals(advanced, successor),
                "removing the current track advances instead of replaying");

            // First track added to an empty shuffled queue must not replay itself at the end.
            var q4 = new QueueService();
            q4.IsShuffle = true;
            q4.AddToEnd(a);
            Check(q4.Next(true) == null, "single shuffled track ends instead of replaying");

            var q5 = new QueueService();
            q5.SetQueue(new[] { a, b, c, d }, 0);
            q5.MoveItem(0, 2);
            Check(q5.GetTrackPaths().SequenceEqual(new[] { b.FilePath, c.FilePath, a.FilePath, d.FilePath }),
                "move reorders the linear queue");

            // Removing the shuffled current track must keep Previous/Next a true roundtrip.
            var pool = new[] { a, b, c, d, f, g };
            var roundtripOk = true;
            for (var i = 0; i < 25 && roundtripOk; i++)
            {
                var q = new QueueService();
                q.SetQueue(pool, 0);
                q.IsShuffle = true;
                q.RepeatMode = RepeatMode.Off;
                q.SelectIndex(0);
                q.Next(true);
                var cur = q.Next(true);
                if (cur == null)
                {
                    roundtripOk = false;
                    break;
                }
                q.RemoveAt(q.GetTrackPaths().ToList().IndexOf(cur.FilePath));
                var current = q.CurrentTrack;
                if (current == null || ReferenceEquals(current, cur))
                {
                    roundtripOk = false;
                    break;
                }
                var nxt = q.Next(true);
                if (nxt != null)
                    roundtripOk = ReferenceEquals(q.Previous(), current);
                else
                {
                    var prv = q.Previous();
                    roundtripOk = ReferenceEquals(prv, current) || ReferenceEquals(q.Next(true), current);
                }
            }
            Check(roundtripOk, "removing the shuffled current track keeps the next/previous roundtrip (25 rounds)");
        }

        private static void LyricsChecks(string tempRoot)
        {
            var folder = Path.Combine(tempRoot, "lyrics");
            Directory.CreateDirectory(folder);
            var service = new LyricsService();

            var song = MakeTrack(folder, "song.mp3");
            File.WriteAllBytes(song.FilePath, Array.Empty<byte>());
            File.WriteAllText(Path.ChangeExtension(song.FilePath, ".lrc"),
                "[ti:Test]\n[offset:250]\n[00:01.00]first\n[02:05.50]later\n");
            var parsed = service.LoadLyricsForTrack(song.FilePath);
            Check(parsed.Count == 2, "lrc parses timed lines only");
            Check(parsed.Count == 2 && Math.Abs(parsed[0].Timestamp.TotalSeconds - 1.25) < 0.01,
                "offset shifts every line");
            Check(parsed.Count == 2 && Math.Abs(parsed[1].Timestamp.TotalSeconds - 125.75) < 0.01,
                "minute timestamps parse");

            var cacheDir = Path.Combine(folder, "cache");
            var longTrack = MakeTrack(folder, "long.mp3", durationSeconds: 7200);
            longTrack.Title = "Long";
            var saved = service.SaveLyricsCache(longTrack,
                new OnlineLyrics { PlainLyrics = "first line\nsecond line" }, cacheDir);
            Check(saved != null && File.Exists(saved), "plain lyrics are cached");
            if (saved != null)
            {
                var roundTripped = service.LoadLyricsForTrack(longTrack, cacheDir);
                Check(roundTripped.Count == 2 && Math.Abs(roundTripped[1].Timestamp.TotalSeconds - 3600) < 1.0,
                    "lines past sixty minutes keep their real timestamps");
            }
        }

        private static void CleanerChecks()
        {
            var cleaner = new MetadataCleanerService();
            var words = MetadataCleanerService.ParseBlocklist(null);

            var cleaned = cleaner.CleanTitle("Cool Song - Free Download", "Some Artist", "ignored.mp3", words);
            Check(cleaned.Title.Contains("Cool Song") && !cleaned.Title.Contains("Free Download"),
                "blocklisted words are stripped from titles");

            var bracketed = cleaner.CleanTitle("My Song (320kbps)", "Some Artist", "ignored.mp3", words);
            Check(bracketed.Title == "My Song", "quality tags in brackets are stripped");

            var fromFile = cleaner.CleanTitle("", "Some Artist", "Some Artist - Real Title.mp3", words);
            Check(fromFile.Title.Length > 0, "blank title falls back to the file name");

            Check(cleaner.CleanAlbum("", words).Length == 0, "blank album stays blank");
            Check(cleaner.CleanAlbum("Unknown Album", words).Length == 0, "placeholder album stays blank");
            Check(cleaner.CleanAlbum("Some Album", words) == "Some Album", "real album name is kept");
        }

        private static void VacuumInto(string dbPath, string target)
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "VACUUM INTO '" + target.Replace("'", "''") + "';";
            cmd.ExecuteNonQuery();
        }

        private static void Execute(string dbPath, string sql, params (string Name, object Value)[] parameters)
        {
            using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in parameters)
                cmd.Parameters.AddWithValue(name, value);
            cmd.ExecuteNonQuery();
        }

        private static bool BackupHasOneTrack(string path)
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
                using var conn = new SqliteConnection(builder.ToString());
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM tracks;";
                return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
            }
            catch { return false; }
        }

        private static long CountTracksInFile(string path)
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
                using var conn = new SqliteConnection(builder.ToString());
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM tracks;";
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
            catch { return -1; }
        }

        private static bool Near(double actual, double expected, double tolerance)
            => Math.Abs(actual - expected) <= tolerance;

        private static void OnlineFixChecks()
        {
            var release = new OnlineRelease { Title = "Found Album", Artist = "Artist" };
            var missing = new OnlineFixItem { Title = "Song A", Artist = "Artist", HasAlbum = false };
            missing.SetResult(release, OnlineFixState.Found);
            var existing = new OnlineFixItem { Title = "Song B", Artist = "Artist", HasAlbum = true, Album = "Keep Me" };
            existing.SetResult(release, OnlineFixState.Found);
            Check(missing.Checked && !existing.Checked && existing.AlbumDetail.Contains("Current: Keep Me"),
                "online lookup ticks only missing-album matches and shows the current album when one exists");
        }

        private static void LoudnessChecks(string tempRoot)
        {
            // Pure gain math.
            Check(Near(LoudnessService.LinearToDb(0.5), -6.0206, 0.01), "linear-to-dB conversion");
            Check(Near(LoudnessService.DbToLinear(-6.0206), 0.5, 0.001), "dB-to-linear conversion");

            var loudBlocks = new[] { 0.25, 0.25, 0.25 };
            Check(Near(LoudnessService.ComputeRmsDb(loudBlocks) ?? double.NaN, -6.0206, 0.01),
                "gated RMS of steady blocks");
            var withSilence = new[] { 0.25, 0.25, 0.25, 0.0000001, 0.0000001, 0.0000001 };
            Check(Near(LoudnessService.ComputeRmsDb(withSilence) ?? double.NaN, -6.0206, 0.01),
                "silence does not drag the gated RMS down");
            var withQuietIntro = new[] { 0.25, 0.25, 0.25, 0.0001, 0.0001, 0.0001 };
            Check(Near(LoudnessService.ComputeRmsDb(withQuietIntro) ?? double.NaN, -6.0206, 0.01),
                "relative gate excludes the quiet intro");
            Check(LoudnessService.ComputeRmsDb(new[] { 0.0, 0.0 }) == null, "silent blocks have no RMS");

            Check(Near(LoudnessService.ComputeGainDb(new LoudnessMeasurement(-10, -3), LoudnessMode.Average), -5, 0.001),
                "average mode turns a loud song down to the target");
            Check(Near(LoudnessService.ComputeGainDb(new LoudnessMeasurement(-30, -2), LoudnessMode.Average), 15, 0.001),
                "average mode raises a quiet song to the target even when its peaks are near the top");
            Check(Near(LoudnessService.ComputeGainDb(new LoudnessMeasurement(-20, -9), LoudnessMode.Peak), 8, 0.001),
                "peak mode matches the loudest peak");
            Check(Near(LoudnessService.ComputeGainDb(new LoudnessMeasurement(-40, -40), LoudnessMode.Peak), 18, 0.001),
                "gain is clamped to the maximum boost");
            Check(LoudnessService.GainLinearFor(-9, -1, false, LoudnessMode.Average) == 1.0,
                "normalization off means unity gain");
            Check(LoudnessService.GainLinearFor(null, null, true, LoudnessMode.Average) == 1.0,
                "unmeasured track means unity gain");
            Check(Near(LoudnessService.GainLinearFor(-9, -1, true, LoudnessMode.Average), 0.501, 0.005),
                "loud song gets a cut");

            // End-to-end measurement of a generated sine WAV (amplitude 0.5, mono).
            var wavPath = Path.Combine(tempRoot, "tone.wav");
            WriteToneWav(wavPath, amplitude: 0.5);
            var measured = LoudnessService.Measure(wavPath);
            Check(measured != null && Near(measured.Value.PeakDb, -6.02, 0.15), "measured peak of a 0.5 sine");
            Check(measured != null && Near(measured.Value.RmsDb, -9.03, 0.35), "measured RMS of a 0.5 sine");
            Check(LoudnessService.Measure(Path.Combine(tempRoot, "missing.wav")) == null,
                "missing file measures as null instead of throwing");

            var stereoWavPath = Path.Combine(tempRoot, "tone-stereo.wav");
            WriteToneWav(stereoWavPath, amplitude: 0.5, channels: 2);
            var measuredStereo = LoudnessService.Measure(stereoWavPath);
            Check(measuredStereo != null && Near(measuredStereo.Value.RmsDb, -6.02, 0.35),
                "stereo channels are summed so mono and stereo songs compare at the same loudness");

            // Persistence: stored, kept across a same-file rescan, dropped when the file changes.
            var folder = Path.Combine(tempRoot, "loud-music");
            Directory.CreateDirectory(folder);
            var loudPathDb = Path.Combine(tempRoot, "loud.db");
            var db = new DatabaseService(loudPathDb);
            var track = MakeTrack(folder, "loud.mp3");
            db.UpsertTracks(new[] { track });
            db.SaveLoudness(track.FilePath, -14.5, -1.2);
            var stored = db.GetAllTracks().Single(t => t.FilePath == track.FilePath);
            Check(stored.LoudnessRmsDb == -14.5 && stored.LoudnessPeakDb == -1.2, "loudness round-trips through SQLite");

            var sameFile = MakeTrack(folder, "loud.mp3");
            sameFile.Title = "Retitled";
            sameFile.FileSize = track.FileSize;
            sameFile.LastModifiedUtc = track.LastModifiedUtc;
            db.UpsertTracks(new[] { sameFile });
            Check(db.GetAllTracks().Single(t => t.FilePath == track.FilePath).LoudnessRmsDb == -14.5,
                "rescan of the same file keeps its loudness");

            var changedFile = MakeTrack(folder, "loud.mp3");
            changedFile.FileSize = track.FileSize + 500;
            changedFile.LastModifiedUtc = track.LastModifiedUtc.AddMinutes(1);
            db.UpsertTracks(new[] { changedFile });
            Check(db.GetAllTracks().Single(t => t.FilePath == track.FilePath).LoudnessRmsDb == null,
                "changed file drops its stale loudness");

            var settings = new AppSettings
            {
                NormalizeVolume = true,
                NormalizeMode = LoudnessMode.Peak,
                DownloadFolder = folder
            };
            db.SaveSettings(settings);
            var loaded = db.LoadSettings();
            Check(loaded.NormalizeVolume && loaded.NormalizeMode == LoudnessMode.Peak && loaded.DownloadFolder == folder,
                "normalization and download settings round-trip");

            // Upgrading a v3 database drops loudness measured with the old channel math.
            var upgradePath = Path.Combine(tempRoot, "loud-upgrade.db");
            var upgradeDb = new DatabaseService(upgradePath);
            var upgradeTrack = MakeTrack(folder, "upgrade.mp3");
            upgradeDb.UpsertTracks(new[] { upgradeTrack });
            upgradeDb.SaveLoudness(upgradeTrack.FilePath, -14.5, -1.2);
            using (var conn = new SqliteConnection($"Data Source={upgradePath};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version = 3;";
                cmd.ExecuteNonQuery();
            }
            var upgraded = new DatabaseService(upgradePath);
            Check(upgraded.GetAllTracks().Single(t => t.FilePath == upgradeTrack.FilePath).LoudnessRmsDb == null,
                "older loudness values are dropped on schema upgrade so songs are re-measured");
        }

        private static void WriteToneWav(string path, double amplitude, int channels = 1)
        {
            const int sampleRate = 8000;
            const int seconds = 1;
            var sampleCount = sampleRate * seconds;
            var blockAlign = channels * 2;
            using var stream = File.Create(path);
            using var writer = new BinaryWriter(stream);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + sampleCount * blockAlign);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * blockAlign);
            writer.Write((short)blockAlign);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(sampleCount * blockAlign);
            for (var i = 0; i < sampleCount; i++)
            {
                var sample = amplitude * Math.Sin(2 * Math.PI * 440.0 * i / sampleRate);
                var value = (short)Math.Round(sample * short.MaxValue);
                for (var c = 0; c < channels; c++)
                    writer.Write(value);
            }
        }

        private static void DownloadChecks()
        {
            var candidates = DownloadService.CandidatePaths(@"C:\app", @"C:\Users\x\AppData\Local",
                @"C:\tools;C:\other tools").ToList();
            Check(candidates.Count == 4
                  && candidates[0].EndsWith("yt-dlp.exe", StringComparison.OrdinalIgnoreCase)
                  && candidates[0].StartsWith(@"C:\app", StringComparison.OrdinalIgnoreCase)
                  && candidates[1].Contains("Needle\\tools", StringComparison.OrdinalIgnoreCase)
                  && candidates[2].StartsWith(@"C:\tools", StringComparison.OrdinalIgnoreCase),
                "yt-dlp candidates are app folder, tools folder, then PATH");
            Check(!DownloadService.CandidatePaths("", "", null).Any(), "no candidate paths without any location");

            Check(DownloadService.BuildSearchArgument("  Daft   Punk\nOne  More\tTime ") == "ytsearch10:Daft Punk One More Time",
                "search query is cleaned into one ytsearch argument");
            Check(DownloadService.BuildSearchArgument("   ") == string.Empty, "blank search query stays blank");
            Check(DownloadService.BuildSearchArgument("Daft Punk One More Time", DownloadSource.SoundCloud) == "scsearch10:Daft Punk One More Time",
                "SoundCloud search uses yt-dlp scsearch prefix");
            var scArgs = DownloadService.BuildSearchArguments("Daft Punk", null, null, DownloadSource.SoundCloud);
            Check(scArgs.Contains("scsearch10:Daft Punk") && !scArgs.Contains("ytsearch10:Daft Punk"),
                "SoundCloud search arguments use scsearch instead of ytsearch");
            Check(DownloadService.BuildSearchArgument("ab") == "ytsearch10:ab", "short search query still searches");

            Check(DownloadService.IsHttpUrl("https://www.youtube.com/watch?v=abc", out _), "https watch link recognized");
            Check(DownloadService.IsHttpUrl("http://127.0.0.1:8080/x", out _), "http link recognized");
            Check(!DownloadService.IsHttpUrl("not a link", out _), "plain text is not a link");
            Check(!DownloadService.IsHttpUrl("ftp://example.com/song", out _), "ftp link is not accepted");
            Check(!DownloadService.IsHttpUrl("https://example.com/a b", out _), "link with a space is not accepted");

            const string sampleJson = """
                {"entries":[
                  {"id":"FGBhQbmPwH8","title":"Daft Punk - One More Time (Official Video)","url":"https://www.youtube.com/watch?v=FGBhQbmPwH8","uploader":"Daft Punk","channel":"Daft Punk","duration":322},
                  {"id":"A2VpR8HahKc","title":"One More Time (Official Audio)","url":"A2VpR8HahKc","channel":"Daft Punk","duration":321},
                  {"id":"","title":"","url":"","duration":null}
                ]}
                """;
            var results = DownloadService.ParseSearchResults(sampleJson);
            Check(results.Count == 2, "search JSON parses the usable entries and skips the rest");
            Check(results[0].Title.Contains("One More Time") && results[0].Artist == "Daft Punk"
                  && results[0].Url == "https://www.youtube.com/watch?v=FGBhQbmPwH8"
                  && results[0].DurationText == "5:22",
                "first result carries title, artist, link and duration");
            Check(results[1].Artist == "Daft Punk"
                  && results[1].Url == "https://www.youtube.com/watch?v=A2VpR8HahKc",
                "bare video id becomes a watch link and channel stands in for uploader");
            Check(DownloadService.ParseSearchResults("not json").Count == 0, "garbage search JSON parses to nothing");
            Check(DownloadService.ParseSearchResults("{}").Count == 0, "entry-less search JSON parses to nothing");

            Check(DownloadService.CleanResultTitle("Tom Odell - Another Love (Official Video)") == "Tom Odell - Another Love",
                "official video decoration is stripped from a result title");
            Check(DownloadService.CleanResultTitle("Little Mix - Shout Out to My Ex [Official Music Video]") == "Little Mix - Shout Out to My Ex",
                "bracketed official video decoration is stripped");
            Check(DownloadService.CleanResultTitle("Little Mix - Wasabi | Official Track") == "Little Mix - Wasabi",
                "trailing official-track segment is stripped");
            Check(DownloadService.CleanResultTitle("Another Love (Live)") == "Another Love (Live)",
                "meaningful brackets like (Live) survive cleaning");
            Check(DownloadService.CleanChannelName("Little Mix - Topic") == "Little Mix", "Topic channel suffix is stripped");
            Check(DownloadService.CleanChannelName("AdeleVEVO") == "Adele", "VEVO channel suffix is stripped");
            var split = DownloadService.SplitArtistAndTitle("Tom Odell - Another Love", "7clouds");
            Check(split.Artist == "Tom Odell" && split.Title == "Another Love",
                "artist is taken from an Artist - Song title");
            var fallbackSplit = DownloadService.SplitArtistAndTitle("Another Love", "Tom Odell - Topic");
            Check(fallbackSplit.Artist == "Tom Odell" && fallbackSplit.Title == "Another Love",
                "channel stands in for the artist when the title has no prefix");

            const string noisyJson = """
                {"entries":[
                  {"id":"a1","title":"Tom Odell - Another Love (Official Video)","url":"https://www.youtube.com/watch?v=a1","channel":"Tom Odell","duration":248},
                  {"id":"a2","title":"Another Love (Lyrics)","url":"https://www.youtube.com/watch?v=a2","channel":"7clouds","duration":242},
                  {"id":"a3","title":"Another Love #shorts","url":"https://www.youtube.com/watch?v=a3","channel":"clips","duration":12},
                  {"id":"a4","title":"Live now","url":"https://www.youtube.com/watch?v=a4","channel":"radio","duration":0,"live_status":"is_live"},
                  {"id":"a1","title":"Tom Odell - Another Love (Official Video)","url":"https://www.youtube.com/watch?v=a1","channel":"Tom Odell","duration":248}
                ]}
                """;
            var cleaned = DownloadService.ParseSearchResults(noisyJson);
            Check(cleaned.Count == 2, "search results drop shorts, live streams and duplicates");
            Check(cleaned[0].Title == "Another Love" && cleaned[0].Artist == "Tom Odell",
                "official result shows the clean song name and artist");
            Check(cleaned[1].Title == "Another Love" && cleaned[1].Artist == "7clouds",
                "third-party channel result keeps its channel as artist");

            const string soundCloudJson = """
                {"entries":[
                  {"id":"123456789","title":"Forss - Flickermood","webpage_url":"https://soundcloud.com/forss/flickermood","uploader":"Forss","duration":231,
                   "thumbnails":[{"url":"https://i1.sndcdn.com/artworks-abc-large.jpg","width":500},{"url":"https://i1.sndcdn.com/artworks-abc-t500x500.jpg","width":500}]}
                ]}
                """;
            var scResults = DownloadService.ParseSearchResults(soundCloudJson);
            Check(scResults.Count == 1 && scResults[0].Artist == "Forss" && scResults[0].Title == "Flickermood"
                  && scResults[0].Url == "https://soundcloud.com/forss/flickermood" && scResults[0].DurationText == "3:51",
                "SoundCloud flat-playlist JSON parses into a clean artist, title, link and duration");
            Check(scResults.Count == 1 && scResults[0].ThumbnailUrl == "https://i1.sndcdn.com/artworks-abc-large.jpg",
                "SoundCloud result keeps its own artwork URL instead of a fabricated YouTube thumbnail");

            Check(new DownloadResultItem { DurationSeconds = 3661 }.DurationText == "1:01:01",
                "hour-long durations format with hours");

            Check(DownloadService.ParseProgressPercent("[download]  42.3% of 1.00MiB at 10.00KiB/s") == 42.3,
                "progress percent parses from a download line");
            Check(DownloadService.ParseProgressPercent("[download] 100% of 302.04KiB in 00:01") == 100,
                "completed progress parses");
            Check(DownloadService.ParseProgressPercent("[youtube] Extracting URL") == null,
                "non-progress lines have no percent");

            Check(DownloadService.ParseDestinationLine("[download] Destination: C:\\music\\a file.m4a") == @"C:\music\a file.m4a",
                "destination line yields the saved path");
            Check(DownloadService.ParseDestinationLine("[info] abc: Downloading 1 format(s): 140") == null,
                "non-destination lines yield no path");

            Check(DownloadService.ExtractError("noise\nERROR: Private video\n") == "Private video",
                "yt-dlp error lines are surfaced without the ERROR prefix");

            Check(DownloadService.IsPathInside(@"C:\Music\Album\song.mp3", @"C:\Music"), "subfolder file is inside the folder");
            Check(DownloadService.IsPathInside(@"C:\Music", @"C:\Music"), "the folder itself counts as inside");
            Check(!DownloadService.IsPathInside(@"C:\Music2\song.mp3", @"C:\Music"), "sibling prefix folder is not inside");
            Check(!DownloadService.IsPathInside(null, @"C:\Music"), "missing path is not inside");

            var dlArgs = DownloadService.BuildDownloadArguments("https://example.com/watch?v=abc", @"C:\music", null);
            Check(dlArgs.Contains("--rate-limit")
                  && dlArgs[dlArgs.IndexOf("--rate-limit") + 1] == "20M"
                  && dlArgs.Contains("bestaudio[ext=m4a]/bestaudio[ext=mp3]/bestaudio")
                  && dlArgs[^1] == "https://example.com/watch?v=abc",
                "download arguments rate-limit, pick ready-made audio, and end with the URL");
            var templateArg = dlArgs[dlArgs.IndexOf("-o") + 1];
            Check(!templateArg.Contains("%(id)s") && templateArg.EndsWith("%(title)s.%(ext)s") && dlArgs.Contains("--windows-filenames"),
                "download filenames use the clean title without bracketed video ids");
            var dlArgsWithProxy = DownloadService.BuildDownloadArguments("https://example.com/x", @"C:\music", "http://127.0.0.1:8080");
            Check(dlArgsWithProxy.Contains("--proxy") && dlArgsWithProxy[^1] == "https://example.com/x",
                "configured proxy is passed to yt-dlp");

            Check(DownloadService.CleanResultTitle("Little Mix - Black Magic [MkElfR_NPBI]") == "Little Mix - Black Magic",
                "trailing YouTube video id brackets are stripped from titles");
            var cleanedPair = MetadataCleanerService.CleanArtistAndTitle("Little Mix - Black Magic [MkElfR_NPBI]", "Little Mix");
            Check(cleanedPair.Title == "Black Magic" && cleanedPair.Artist == "Little Mix",
                "artist-prefixed video title is split into clean artist and title");
            var noDashPair = MetadataCleanerService.CleanArtistAndTitle("Little Mix Black Magic", "Little Mix");
            Check(noDashPair.Title == "Black Magic" && noDashPair.Artist == "Little Mix",
                "repeated artist name without a dash is stripped from song title");
            var unknownPair = MetadataCleanerService.CleanArtistAndTitle("Little Mix - Black Magic [MkElfR_NPBI]", "Unknown Artist");
            Check(unknownPair.Title == "Black Magic" && unknownPair.Artist == "Little Mix",
                "unknown artist is recovered from an Artist - Song filename title");
            Check(MetadataCleanerService.CleanArtistAndTitle("Another Love (Live)", "7clouds").Title == "Another Love (Live)",
                "live take brackets survive title cleanup");

            var searchLookup = OnlineMetadataService.CleanSongForSearch(new OnlineSongLookup
            {
                Title = "Little Mix - Black Magic [MkElfR_NPBI]",
                Artist = "Little Mix"
            });
            Check(searchLookup.Title == "Black Magic"
                  && OnlineMetadataService.SongSearchTerm(searchLookup.Title, searchLookup.Artist) == "Black Magic Little Mix",
                "online search term strips video id and names the singer once");
            Check(OnlineMetadataService.SongSearchTerm("Little Mix Black Magic", "Little Mix") == "Little Mix Black Magic",
                "search term never repeats a singer already in the typed song text");

            var cleanerWithIds = new MetadataCleanerService();
            var cleanedTags = cleanerWithIds.CleanTitle("Little Mix - Black Magic [MkElfR_NPBI]", "Unknown Artist",
                @"C:\music\Little Mix - Black Magic [MkElfR_NPBI].m4a", MetadataCleanerService.ParseBlocklist(null));
            Check(cleanedTags.Title == "Black Magic" && cleanedTags.Artist == "Little Mix",
                "library tag cleaning removes video ids and splits artist from filename title");

            var dlNameRoot = Path.Combine(Path.GetTempPath(), "needle-dl-name-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dlNameRoot);
            try
            {
                var rawFile = Path.Combine(dlNameRoot, "Little Mix - Black Magic [MkElfR_NPBI].m4a");
                File.WriteAllText(rawFile, "audio-bytes");
                var cleanFile = DownloadService.GiveCleanFileName(rawFile, "Little Mix", "Black Magic");
                Check(File.Exists(cleanFile) && Path.GetFileName(cleanFile) == "Little Mix - Black Magic.m4a" && File.ReadAllText(cleanFile) == "audio-bytes",
                    "freshly downloaded file is renamed to a clean Artist - Title file");

                var secondRaw = Path.Combine(dlNameRoot, "Little Mix - Black Magic [other12345].m4a");
                File.WriteAllText(secondRaw, "second-copy");
                var secondClean = DownloadService.GiveCleanFileName(secondRaw, "Little Mix", "Black Magic");
                Check(Path.GetFileName(secondClean) == "Little Mix - Black Magic (2).m4a" && File.ReadAllText(cleanFile) == "audio-bytes",
                    "clean download naming never overwrites an existing file");
            }
            finally
            {
                try { Directory.Delete(dlNameRoot, true); } catch { }
            }

            var sanitized = DownloadService.SanitizePathVariable(@"C:\good;C:\junction;C:\good;;C:\bad", @"C:\app",
                e => e == @"C:\good");
            Check(sanitized == @"C:\app;C:\good",
                "child PATH keeps yt-dlp folder and usable entries, drops junction/missing/duplicates");
        }

        private static void RegressionChecks(string tempRoot)
        {
            var root = Path.Combine(tempRoot, "regression");
            Directory.CreateDirectory(root);
            var folder = Path.Combine(root, "music");
            Directory.CreateDirectory(folder);

            // A zero-length main database must restore from a healthy backup instead of
            // being opened as a brand new empty library.
            var restorePath = Path.Combine(root, "restore.db");
            var seed = new DatabaseService(restorePath);
            seed.UpsertTracks(new[] { MakeTrack(folder, "seed.mp3") });
            VacuumInto(restorePath, restorePath + ".bak");
            File.WriteAllBytes(restorePath, Array.Empty<byte>());
            var restored = new DatabaseService(restorePath);
            Check(restored.GetAllTracks().Count == 1, "0-byte database restores the healthy backup");

            // An empty user_version=0 database must not overwrite that backup.
            var emptyPath = Path.Combine(root, "empty-version.db");
            var emptyBackup = emptyPath + ".bak";
            var seed2 = new DatabaseService(emptyPath);
            seed2.UpsertTracks(new[] { MakeTrack(folder, "seed2.mp3") });
            VacuumInto(emptyPath, emptyBackup);
            using (var conn = new SqliteConnection($"Data Source={emptyPath};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DROP TABLE IF EXISTS tracks; PRAGMA user_version = 0;";
                cmd.ExecuteNonQuery();
            }
            _ = new DatabaseService(emptyPath);
            Check(BackupHasOneTrack(emptyBackup), "empty user_version=0 database does not replace a healthy backup");

            // A deleted main database is restored from the backup instead of starting empty.
            var missingPath = Path.Combine(root, "missing.db");
            var missingSeed = new DatabaseService(missingPath);
            missingSeed.UpsertTracks(new[] { MakeTrack(folder, "missing-seed.mp3") });
            VacuumInto(missingPath, missingPath + ".bak");
            File.Delete(missingPath);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                try { File.Delete(missingPath + suffix); } catch { }
            }
            var fromMissing = new DatabaseService(missingPath);
            Check(fromMissing.GetAllTracks().Count == 1 && fromMissing.RecoveryNotice != null,
                "missing database file restores the healthy backup");

            // A backup from a newer schema version must be rejected so the app can still start.
            var newerPath = Path.Combine(root, "newer.db");
            var newerSeed = new DatabaseService(newerPath);
            newerSeed.UpsertTracks(new[] { MakeTrack(folder, "newer-seed.mp3") });
            VacuumInto(newerPath, newerPath + ".bak");
            Execute(newerPath + ".bak", "PRAGMA user_version = 99;");
            File.Delete(newerPath);
            var newerDb = new DatabaseService(newerPath);
            Check(newerDb.GetAllTracks().Count == 0,
                "backup from a newer schema version is not restored");

            // A damaged live database with a valid header restores the backup on startup.
            var damagedPath = Path.Combine(root, "damaged.db");
            var damagedSeed = new DatabaseService(damagedPath);
            damagedSeed.UpsertTracks(new[] { MakeTrack(folder, "damaged-seed.mp3") });
            VacuumInto(damagedPath, damagedPath + ".bak");
            using (var fs = new FileStream(damagedPath, FileMode.Open, FileAccess.Write, FileShare.None))
                fs.SetLength(120);
            var damagedDb = new DatabaseService(damagedPath);
            Check(damagedDb.GetAllTracks().Count == 1, "damaged live database restores the healthy backup");

            // Folder purge takes a safety snapshot first, so purged rows stay recoverable.
            var purgePath = Path.Combine(root, "purge.db");
            var purgeDb = new DatabaseService(purgePath);
            purgeDb.UpsertTracks(new[] { MakeTrack(folder, "purge-a.mp3"), MakeTrack(folder, "purge-b.mp3") });
            purgeDb.RemoveTracksUnderFolder(folder);
            Check(purgeDb.GetAllTracks().Count == 0 && CountTracksInFile(purgePath + ".bak") == 2,
                "folder purge writes a backup before deleting tracks");

            // Case-duplicate healing keeps the duplicate's artwork, IDs, earlier added date and
            // merges override fields instead of dropping one whole override row.
            var healPath = Path.Combine(root, "heal.db");
            _ = new DatabaseService(healPath);
            Execute(healPath,
                "INSERT INTO tracks (file_path,title,artist,album,folder_path,last_modified_utc,date_added_utc,artwork_path,isrc) " +
                "VALUES ('C:\\m\\Song.mp3','Song','Artist','Album','C:\\m','2020-01-01T00:00:00Z','2021-01-01T00:00:00Z',NULL,'');");
            Execute(healPath,
                "INSERT INTO tracks (file_path,title,artist,album,folder_path,last_modified_utc,date_added_utc,artwork_path,isrc) " +
                "VALUES ('C:\\m\\song.mp3','Song','Artist','Album','C:\\m','2020-01-01T00:00:00Z','2020-01-01T00:00:00Z','C:\\art\\cover.png','USABC1234567');");
            Execute(healPath, "INSERT INTO track_overrides (track_path,title) VALUES ('C:\\m\\Song.mp3','Kept Title');");
            Execute(healPath, "INSERT INTO track_overrides (track_path,album,cover_path) VALUES ('C:\\m\\song.mp3','Kept Album','C:\\c.png');");
            var healed = new DatabaseService(healPath);
            var healedTracks = healed.GetAllTracks();
            var healedOverrides = healed.GetOverrides();
            Check(healedTracks.Count == 1
                  && healedTracks[0].ArtworkPath == @"C:\art\cover.png"
                  && healedTracks[0].Isrc == "USABC1234567"
                  && healedTracks[0].DateAddedUtc.Year == 2020
                  && healedOverrides.TryGetValue(healedTracks[0].FilePath, out var mergedOverride)
                  && mergedOverride.Title == "Kept Title" && mergedOverride.Album == "Kept Album" && mergedOverride.CoverPath == @"C:\c.png",
                "case-duplicate healing merges fields and overrides instead of dropping them");

            // Unrelated same-title songs with different identity signals must not adopt each other.
            var loosePath = Path.Combine(root, "loose.db");
            var looseDb = new DatabaseService(loosePath);
            var looseOld = MakeTrack(folder, "loose-old.mp3");
            looseOld.Title = "Shared Title";
            looseOld.Artist = "Artist One";
            looseOld.Album = "Album One";
            var looseOther = MakeTrack(Path.Combine(root, "other-music"), "loose-other.mp3");
            looseOther.Title = "Shared Title";
            looseOther.Artist = "Artist Two";
            looseOther.Album = "Album Two";
            looseOther.DurationSeconds = looseOld.DurationSeconds + 0.5;
            looseDb.UpsertTracks(new[] { looseOld, looseOther });
            Execute(loosePath, "UPDATE tracks SET play_count = 7 WHERE file_path = $p;", ("$p", looseOld.FilePath));
            looseDb.AdoptRenamedTracks(new[] { looseOld.FilePath });
            Check(looseDb.GetAllTracks().Single(t => t.FilePath == looseOther.FilePath).PlayCount == 0,
                "loose rename adoption requires a strong multi-signal match");

            // An unparsable history timestamp falls back to the Unix epoch, not "now".
            var badDatePath = Path.Combine(root, "baddate.db");
            var badDateDb = new DatabaseService(badDatePath);
            Execute(badDatePath,
                "INSERT INTO play_history (track_path,title,artist,album,duration_seconds,listened_seconds,played_at_utc) " +
                "VALUES ('x.mp3','X','A','B',180,60,'not-a-date');");
            Check(badDateDb.GetPlayHistory().Single().PlayedAtUtc == DateTime.UnixEpoch,
                "unparsable history timestamps fall back to the Unix epoch");

            // A placeholder ISRC must not link unrelated songs, and a path reported twice
            // (differing only in casing) must not transfer a play count twice.
            var adoptPath = Path.Combine(root, "adopt.db");
            var adopt = new DatabaseService(adoptPath);
            var oldTrack = MakeTrack(folder, "old.mp3");
            oldTrack.Isrc = "000000000000";
            var unrelated = MakeTrack(folder, "unrelated.mp3");
            unrelated.Isrc = "000000000000";
            adopt.UpsertTracks(new[] { oldTrack, unrelated });
            var oldRow = adopt.GetAllTracks().Single(t => t.FilePath == oldTrack.FilePath);
            adopt.SetFavorite(oldRow.Id, true);
            adopt.AdoptRenamedTracks(new[] { oldRow.FilePath });
            Check(!adopt.GetAllTracks().Single(t => t.FilePath == unrelated.FilePath).IsFavorite,
                "placeholder ISRC does not transfer a favorite to an unrelated track");

            var source = MakeTrack(folder, "source.mp3");
            var target = MakeTrack(folder, "target.mp3");
            source.Isrc = target.Isrc = "USABC1234567";
            adopt.UpsertTracks(new[] { source, target });
            Execute(adoptPath, "UPDATE tracks SET play_count = 2 WHERE file_path = $p;", ("$p", source.FilePath));
            adopt.AdoptRenamedTracks(new[] { source.FilePath, source.FilePath.ToLowerInvariant() });
            Check(adopt.GetAllTracks().Single(t => t.FilePath == target.FilePath).PlayCount == 2,
                "duplicate rename paths transfer plays only once");

            // Album-only overrides (what online lookup writes) must survive rename adoption.
            var coverPath = Path.Combine(root, "cover.png");
            File.WriteAllBytes(coverPath, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
            var adoptCover = MakeTrack(folder, "album-only.mp3");
            adopt.UpsertTracks(new[] { adoptCover });
            adopt.SaveOverride(adoptCover.FilePath, new DatabaseService.Override(null, null, "Online Album"));
            adopt.SetArtworkPath(adoptCover.FilePath, coverPath);
            var retagged = MakeTrack(folder, "album-only.flac");
            retagged.Title = adoptCover.Title;
            retagged.Album = "Changed Album";
            retagged.FileSize = 4321;
            retagged.LastModifiedUtc = DateTime.UtcNow.AddMinutes(5);
            adopt.UpsertTracks(new[] { retagged });
            adopt.AdoptRenamedTracks(new[] { adoptCover.FilePath });
            Check(adopt.GetOverrides().TryGetValue(retagged.FilePath, out var adoptedOv)
                  && adoptedOv.Title == null && adoptedOv.Artist == null && adoptedOv.Album == "Online Album",
                "album-only override survives rename and retag adoption");
            var noArtRescan = MakeTrack(folder, "album-only.flac");
            noArtRescan.ArtworkPath = null;
            adopt.UpsertTracks(new[] { noArtRescan });
            Check(adopt.GetAllTracks().Single(t => t.FilePath == retagged.FilePath).ArtworkPath == coverPath,
                "rescan without embedded or folder art preserves online cover");

            // Replacing playlist order with repeated ids must not hit the unique key.
            var playlistPath = Path.Combine(root, "playlist.db");
            var playlistDb = new DatabaseService(playlistPath);
            var p1 = MakeTrack(folder, "p1.mp3");
            var p2 = MakeTrack(folder, "p2.mp3");
            playlistDb.UpsertTracks(new[] { p1, p2 });
            var rows = playlistDb.GetAllTracks();
            var playlist = playlistDb.CreatePlaylist("repeats");
            try
            {
                playlistDb.ReplacePlaylistOrder(playlist.Id, new[] { rows[0].Id, rows[0].Id, rows[1].Id });
                Check(playlistDb.GetPlaylistTracks(playlist.Id).Count == 2,
                    "duplicate track ids are inserted into a playlist once");
            }
            catch (Exception)
            {
                Check(false, "duplicate track ids are inserted into a playlist once");
            }

            // Non-finite settings, durations and history values must never throw.
            static bool DurationFormats(double value)
            {
                try
                {
                    _ = new Track { DurationSeconds = value }.DurationText;
                    _ = DurationFormat.FormatLongDuration(value);
                    return true;
                }
                catch { return false; }
            }
            Check(DurationFormats(double.NaN) && DurationFormats(double.PositiveInfinity) && DurationFormats(1e15),
                "non-finite and huge durations format without crashing");

            var settingsPath = Path.Combine(root, "settings.db");
            var settingsDb = new DatabaseService(settingsPath);
            settingsDb.SaveSettings(new AppSettings { Volume = double.NaN });
            Check(double.IsFinite(new DatabaseService(settingsPath).LoadSettings().Volume),
                "NaN volume is ignored when settings load");
            Execute(settingsPath, "INSERT INTO settings(key,value) VALUES('queue_position','NaN') ON CONFLICT(key) DO UPDATE SET value=excluded.value;");
            Check(double.IsFinite(new DatabaseService(settingsPath).LoadQueueState().PositionSeconds),
                "non-finite queue position is ignored when state loads");
            Execute(settingsPath, "INSERT INTO settings(key,value) VALUES('queue_position','Infinity') ON CONFLICT(key) DO UPDATE SET value=excluded.value;");
            Check(double.IsFinite(new DatabaseService(settingsPath).LoadQueueState().PositionSeconds),
                "infinite queue position is ignored when state loads");
            try
            {
                settingsDb.RecordPlay(new PlayHistoryEntry { DurationSeconds = double.NaN, ListenedSeconds = double.NaN, PlayedAtUtc = DateTime.UtcNow });
                Check(true, "NaN play history is stored safely");
            }
            catch (Exception)
            {
                Check(false, "NaN play history is stored safely");
            }

            var overflowPath = Path.Combine(root, "overflow.db");
            _ = new DatabaseService(overflowPath);
            Execute(overflowPath, "INSERT INTO tracks (file_path,title,artist,album,folder_path,last_modified_utc,date_added_utc,play_count) "
                + "VALUES ('huge.mp3','huge','a','b','f','2020-01-01T00:00:00Z','2020-01-01T00:00:00Z',2147483648);");
            Check(new DatabaseService(overflowPath).GetAllTracks().Single().PlayCount == int.MaxValue,
                "play count above the int range is clamped on read");

            var cleaner = new MetadataCleanerService();
            var words = MetadataCleanerService.ParseBlocklist(null);
            try
            {
                _ = cleaner.CleanTitle("Song", "Artist", null!, words);
                Check(true, "a null file path does not crash title cleaning");
            }
            catch (Exception)
            {
                Check(false, "a null file path does not crash title cleaning");
            }
            Check(cleaner.CleanTitle("1999", "Artist", "track01.mp3", words).Title == "1999",
                "numeric song titles are not treated as junk");
            Check(cleaner.CleanTitle("4:44", "Artist", "track04.mp3", words).Title == "4:44",
                "numeric titles with punctuation are not treated as junk");
            Check(OnlineMetadataService.SongTitlesMatch("Café (Remastered 2009)", "cafe [Live]"),
                "accented titles compare equal after folding");

            // A handler that starts the next track from PlayRecorded must not have it wiped.
            var historyPath = Path.Combine(root, "history.db");
            var historyDb = new DatabaseService(historyPath);
            var history = new ListeningHistoryService(historyDb);
            var ta = MakeTrack(folder, "ta.mp3", 10);
            var tb = MakeTrack(folder, "tb.mp3", 10);
            history.PlayRecorded += (_, t) => { if (ReferenceEquals(t, ta)) history.BeginTrack(tb); };
            history.BeginTrack(ta);
            var listenedField = typeof(ListeningHistoryService).GetField("_listenedSeconds",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            listenedField.SetValue(history, 10.0);
            history.Flush();
            listenedField.SetValue(history, 10.0);
            history.Flush();
            var plays = historyDb.GetPlayHistory();
            Check(plays.Count == 2 && plays.Any(p => p.TrackPath == ta.FilePath)
                    && plays.Any(p => p.TrackPath == tb.FilePath),
                "PlayRecorded can start the next track without losing it");

            var lyrics = new LyricsService();
            var lyricsCache = Path.Combine(root, "lyrics-cache");
            var longSong = MakeTrack(folder, "verylong.mp3", 60_000);
            longSong.Title = "VeryLong";
            var savedLong = lyrics.SaveLyricsCache(longSong, new OnlineLyrics { PlainLyrics = "first\nsecond" }, lyricsCache);
            Check(savedLong != null && lyrics.LoadLyricsForTrack(longSong, lyricsCache).Count == 2,
                "plain lyrics past 1000 minutes parse back");
            Check(lyrics.SaveLyricsCache(longSong, new OnlineLyrics { PlainLyrics = null! }, lyricsCache) == null,
                "null plain lyrics are rejected without throwing");

            var queue = new QueueService();
            var qa = MakeTrack(folder, "qa.mp3");
            var qb = MakeTrack(folder, "qb.mp3");
            queue.SetQueue(new[] { qa, qb }, 0);
            queue.IsShuffle = true;
            queue.RepeatMode = RepeatMode.Off;
            queue.SelectIndex(0);
            queue.Next(true);
            Check(queue.Next(false) == null,
                "manual next at the end of a shuffled queue does not wrap with repeat off");
        }

        private static void SleepTimerChecks()
        {
            var timer = new SleepTimerService();
            timer.Set(SleepTimerOption.EndOfTrack);
            Check(timer.IsEndOfTrack && timer.StatusLabel.Length > 0, "end-of-track timer reports its state");
            Check(timer.ConsumeEndOfTrack(), "end-of-track fires once");
            Check(!timer.ConsumeEndOfTrack(), "end-of-track does not fire twice");
        }
    }
}
