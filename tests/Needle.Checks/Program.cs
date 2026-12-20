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
    internal static class Program
    {
        private static int _failures;

        private static int Main()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "needle-checks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                DatabaseChecks(tempRoot);
                ScannerChecks(tempRoot);
                QueueChecks();
                LyricsChecks(tempRoot);
                CleanerChecks();
                SleepTimerChecks();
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

            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA user_version;";
                Check(Convert.ToInt32(cmd.ExecuteScalar()) == 2, "schema version stamped");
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

            db.SaveQueueState(new[] { one.FilePath, two.FilePath }, 1, 42.5);
            var queue = new DatabaseService(dbPath).LoadQueueState();
            Check(queue.TrackPaths.Count == 2 && queue.CurrentIndex == 1 && Math.Abs(queue.PositionSeconds - 42.5) < 0.01,
                "queue state round-trips");
            db.SaveQueuePosition(0, 7.25);
            var moved = new DatabaseService(dbPath).LoadQueueState();
            Check(moved.TrackPaths.Count == 2 && moved.CurrentIndex == 0 && Math.Abs(moved.PositionSeconds - 7.25) < 0.01,
                "position-only save keeps the queue intact");

            db.SaveOverride(one.FilePath, new DatabaseService.Override("New Title", "New Artist", "New Album"));
            var overrides = new DatabaseService(dbPath).GetOverrides();
            Check(overrides.TryGetValue(one.FilePath, out var o) && o.Title == "New Title",
                "tag override round-trips");

            db.SaveOverride(two.FilePath, new DatabaseService.Override(null!, null!, null!));
            var withNulls = new DatabaseService(dbPath).GetOverrides();
            Check(withNulls.TryGetValue(two.FilePath, out var n) && n.Title.Length == 0,
                "null override fields read back as empty instead of throwing");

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
