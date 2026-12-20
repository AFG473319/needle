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
                Check(Convert.ToInt32(cmd.ExecuteScalar()) == 1, "schema version stamped");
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
            Check(true, "history flush below threshold does not throw");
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
