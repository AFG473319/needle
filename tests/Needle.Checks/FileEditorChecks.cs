using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Needle.Models;
using Needle.Services;
using TagLib;
using File = System.IO.File;

namespace Needle.Checks
{
    internal static partial class Program
    {
        private static void DownloadThumbnailChecks()
        {
            const string json = @"{
              ""entries"": [
                {
                  ""id"": ""MkElfR_NPBI"",
                  ""title"": ""Little Mix - Black Magic (Official Video)"",
                  ""channel"": ""LittleMixVEVO"",
                  ""webpage_url"": ""https://www.youtube.com/watch?v=MkElfR_NPBI"",
                  ""duration"": 215,
                  ""thumbnail"": ""https://i.ytimg.com/vi/MkElfR_NPBI/default.jpg"",
                  ""thumbnails"": [
                    { ""url"": ""https://i.ytimg.com/vi/MkElfR_NPBI/default.jpg"", ""width"": 120, ""height"": 90 },
                    { ""url"": ""https://i.ytimg.com/vi/MkElfR_NPBI/mqdefault.jpg"", ""width"": 320, ""height"": 180 }
                  ]
                },
                {
                  ""id"": ""abc"",
                  ""title"": ""Non-YouTube Track"",
                  ""channel"": ""Channel"",
                  ""webpage_url"": ""https://soundcloud.com/artist/song"",
                  ""duration"": 200,
                  ""thumbnails"": [
                    { ""url"": ""https://i1.sndcdn.com/artworks-1-large.jpg"", ""width"": 500, ""height"": 500 }
                  ]
                }
              ]
            }";
            var results = DownloadService.ParseSearchResults(json);
            Check(results.Count == 2 && results[0].ThumbnailUrl == "https://i.ytimg.com/vi/MkElfR_NPBI/hqdefault.jpg",
                "download search picks the canonical YouTube cover thumbnail URL for a video id");
            Check(results.Count == 2 && results[1].ThumbnailUrl == "https://i1.sndcdn.com/artworks-1-large.jpg",
                "non-YouTube results fall back to thumbnails from the extractor");

            using var doc = JsonDocument.Parse("{\"thumbnails\":[{\"url\":\"https://example.com/a.jpg\",\"width\":640}]}");
            Check(DownloadService.ExtractThumbnailUrl(doc.RootElement, "plainid") == "https://example.com/a.jpg",
                "thumbnail extractor falls back to thumbnails array for non-YouTube ids");
            Check(DownloadService.ExtractThumbnailUrl(doc.RootElement, "MkElfR_NPBI") == "https://i.ytimg.com/vi/MkElfR_NPBI/hqdefault.jpg",
                "thumbnail extractor uses i.ytimg hqdefault when only a YouTube id is present");

            Check(DownloadService.TryGetYouTubeVideoId("https://music.youtube.com/watch?v=dQw4w9WgXcQ&list=OLAK5", out var vid1) && vid1 == "dQw4w9WgXcQ",
                "YouTube Music watch link yields video id for cover");
            Check(DownloadService.TryGetYouTubeVideoId("https://youtu.be/dQw4w9WgXcQ?t=10", out var vid2) && vid2 == "dQw4w9WgXcQ",
                "youtu.be short link yields video id for cover");
            Check(!DownloadService.TryGetYouTubeVideoId("https://soundcloud.com/artist/song", out _),
                "non-YouTube links do not fake a YouTube cover");

            var item = new DownloadResultItem();
            var notified = new List<string>();
            item.PropertyChanged += (_, e) => { if (e.PropertyName != null) notified.Add(e.PropertyName); };
            item.Thumbnail = new System.Windows.Media.Imaging.BitmapImage();
            Check(item.HasThumbnail && notified.Contains("Thumbnail") && notified.Contains("HasThumbnail"),
                "DownloadResultItem raises change notifications for thumbnail bindings");
        }

        private static void FileEditorChecks(string tempRoot)
        {
            var folder = Path.Combine(tempRoot, "file-editor");
            Directory.CreateDirectory(folder);

            // Pure filename rules.
            var messy = TrackFileEditorService.SanitizeFileStem("  AC/DC: Highway <Star>?  ");
            Check(!messy.Any(Path.GetInvalidFileNameChars().Contains) && !messy.Contains('/') && !messy.Contains(':') && messy.Length > 0,
                "filename sanitizer strips Windows-forbidden characters");
            Check(TrackFileEditorService.SanitizeFileStem("song.mp3") == "song", "typed extension is stripped from filename stem");
            Check(TrackFileEditorService.SanitizeFileStem("CON") == "_CON", "Windows reserved device names are prefixed safely");
            Check(TrackFileEditorService.BuildFileStem(TrackFileEditorService.RenameArtistTitle, "Black Magic", "Little Mix", 3) == "Little Mix - Black Magic",
                "Artist - Title stem builds cleanly");
            Check(TrackFileEditorService.BuildFileStem(TrackFileEditorService.RenameTrackTitle, "Black Magic", "Little Mix", 3) == "03 - Black Magic",
                "Track number - Title stem zero-pads track number");
            Check(TrackFileEditorService.BuildFileStem(TrackFileEditorService.RenameArtistTitle, "Song", "Unknown Artist", 0) == "Song",
                "Unknown Artist is omitted from Artist - Title stems");

            // Collision-safe naming never targets another existing file.
            var existingB = Path.Combine(folder, "B.mp3");
            File.WriteAllBytes(existingB, new byte[] { 9, 9, 9 });
            var ownA = Path.Combine(folder, "A.mp3");
            File.WriteAllBytes(ownA, new byte[] { 1 });
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var target1 = TrackFileEditorService.ResolveCollisionFreeTarget(folder, "B", ".mp3", ownA, reserved);
            var target2 = TrackFileEditorService.ResolveCollisionFreeTarget(folder, "B", ".mp3", ownA, reserved);
            Check(target1 != existingB && target2 != target1 && target2.Contains("(3)") && File.ReadAllBytes(existingB)[0] == 9,
                "collision-free target never overwrites existing files or other batch targets");

            // Cover art conversion (PNG -> JPEG bytes for embedding).
            var pngPath = MakeTestPng(folder, "cover-source.png");
            var jpegBytes = TrackFileEditorService.PrepareCoverJpeg(pngPath);
            Check(jpegBytes != null && jpegBytes.Length > 10 && jpegBytes[0] == 0xFF && jpegBytes[1] == 0xD8,
                "PNG cover is re-encoded to JPEG bytes for embedding");
            Check(TrackFileEditorService.PrepareCoverJpeg(Path.Combine(folder, "missing.png")) == null,
                "missing cover returns null instead of throwing");

            // Real MP3 stream (valid MPEG-1 Layer III frames) written with real tags and cover art.
            var mp3Path = Path.Combine(folder, "raw-download.mp3");
            WriteSyntheticMp3(mp3Path);

            var editResult = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit("Black Magic", "Little Mix", "Get Weird", 4, jpegBytes, RemoveCover: false));
            Check(editResult.Ok && editResult.Changed, "tags and embedded cover write into an MP3 file");

            var mtimeBeforeNoOp = File.GetLastWriteTimeUtc(mp3Path);
            var noOpResult = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit("Black Magic", "Little Mix", "Get Weird", 4, jpegBytes, RemoveCover: false));
            Check(noOpResult.Ok && !noOpResult.Changed && File.GetLastWriteTimeUtc(mp3Path) == mtimeBeforeNoOp,
                "writing identical tags and cover is a no-op that leaves file timestamp untouched");

            using (var reopened = TagLib.File.Create(mp3Path))
            {
                Check(reopened.Tag.Title == "Black Magic" && reopened.Tag.FirstPerformer == "Little Mix"
                      && reopened.Tag.Album == "Get Weird" && reopened.Tag.Track == 4,
                    "written MP3 title, artist, album and track number read back from the file itself");
                Check(reopened.Tag.Pictures.Length == 1
                      && reopened.Tag.Pictures[0].MimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase)
                      && reopened.Tag.Pictures[0].Data.Data.Length > 0,
                    "cover image is embedded inside the audio file");
            }

            // Partial update leaves other tags alone.
            var partialResult = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit(null, null, "Salute", null, null, RemoveCover: false));
            using (var reopened = TagLib.File.Create(mp3Path))
            {
                Check(partialResult.Ok && reopened.Tag.Title == "Black Magic" && reopened.Tag.Album == "Salute" && reopened.Tag.Track == 4,
                    "partial tag update changes album while keeping title and track number");
            }

            // Remove embedded cover from file.
            var removeCover = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit(null, null, null, null, null, RemoveCover: true));
            using (var reopened = TagLib.File.Create(mp3Path))
            {
                Check(removeCover.Ok && reopened.Tag.Pictures.Length == 0, "removing cover clears embedded pictures from the file");
            }

            // Read-only file fails gracefully without touching tags.
            File.SetAttributes(mp3Path, FileAttributes.ReadOnly);
            var readOnlyResult = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit("Should Fail", null, null, null, null, false));
            var readOnlyNoOp = TrackFileEditorService.WriteTags(mp3Path,
                new TrackFileEditorService.TagEdit("Black Magic", "Little Mix", "Salute", 4, null, false));
            File.SetAttributes(mp3Path, FileAttributes.Normal);
            Check(!readOnlyResult.Ok && !string.IsNullOrWhiteSpace(readOnlyResult.Error), "read-only file fails gracefully with a message");
            Check(readOnlyNoOp.Ok && !readOnlyNoOp.Changed, "read-only file that already matches is reported as unchanged, not failed");

            var unsupportedPath = Path.Combine(folder, "unsupported.bin");
            File.WriteAllBytes(unsupportedPath, new byte[64]);
            var unsupportedResult = TrackFileEditorService.WriteTags(unsupportedPath,
                new TrackFileEditorService.TagEdit("Nope", null, null, null, null, false));
            Check(!unsupportedResult.Ok, "unsupported format fails gracefully");

            // Rename on disk moves adjacent .lrc and never overwrites another file.
            var lrcPath = Path.ChangeExtension(mp3Path, ".lrc");
            File.WriteAllText(lrcPath, "[00:01.00]test lyric");
            var targetStem = TrackFileEditorService.BuildFileStem(TrackFileEditorService.RenameArtistTitle, "Black Magic", "Little Mix", 4);
            var plannedTarget = TrackFileEditorService.ResolveCollisionFreeTarget(folder, targetStem, ".mp3", mp3Path, reserved);
            var renamed = TrackFileEditorService.RenameOnDisk(mp3Path, plannedTarget);
            Check(renamed.Ok && File.Exists(renamed.NewPath) && !File.Exists(mp3Path)
                  && File.Exists(Path.ChangeExtension(renamed.NewPath, ".lrc")) && !File.Exists(lrcPath),
                "renaming on disk moves the audio file and its adjacent .lrc lyrics");

            var blockedRename = TrackFileEditorService.RenameOnDisk(renamed.NewPath, existingB);
            Check(!blockedRename.Ok && File.Exists(renamed.NewPath) && File.ReadAllBytes(existingB).Length == 3,
                "rename refuses to overwrite an existing file");

            // Database repoint by id keeps playlists, favorites, play counts, queue, history and remaining overrides.
            var dbPath = Path.Combine(folder, "rename.db");
            {
                var db = new DatabaseService(dbPath);
                var trackB = MakeTrack(folder, "track-b.mp3");
                db.UpsertTracks(new[] { trackB });
                var rowB = db.GetAllTracks().Single(t => t.FilePath == trackB.FilePath);
                File.Copy(renamed.NewPath, trackB.FilePath, overwrite: true);

                db.SetFavorite(rowB.Id, true);
                Execute(dbPath, "UPDATE tracks SET play_count = 12 WHERE id = $id;", ("$id", rowB.Id));
                var pl = db.CreatePlaylist("Favorites Mix");
                db.ReplacePlaylistOrder(pl.Id, new[] { rowB.Id });
                db.SaveOverride(rowB.FilePath, new DatabaseService.Override("Override Title", "Override Artist", "Override Album"));
                db.SaveQueueState(new[] { rowB.FilePath }, 0, 4.5);
                Execute(dbPath, "INSERT INTO play_history (track_path,title,artist,album,duration_seconds,listened_seconds,played_at_utc) VALUES ($p,'t','a','b',200,60,'2026-01-01T00:00:00Z');",
                    ("$p", rowB.FilePath));

                // Clear only the title override; artist and album overrides must survive.
                db.ClearOverrideFields(rowB.FilePath, title: true, artist: false, album: false);
                var afterClear = db.GetOverrides()[rowB.FilePath];
                Check(afterClear.Title == null && afterClear.Artist == "Override Artist" && afterClear.Album == "Override Album",
                    "ClearOverrideFields clears only written tag fields");

                var newPathB = Path.Combine(folder, "Renamed - Track B.mp3");
                var moveB = TrackFileEditorService.RenameOnDisk(rowB.FilePath, newPathB);
                db.UpdateTrackPathCasing(rowB.Id, rowB.FilePath, moveB.NewPath);

                var afterMove = db.GetAllTracks().SingleOrDefault(t => t.FilePath == moveB.NewPath);
                Check(afterMove != null && afterMove.Id == rowB.Id && afterMove.IsFavorite && afterMove.PlayCount == 12,
                    "rename by id keeps the same row, favorite and play count");
                Check(db.GetPlaylistTracks(pl.Id).Count == 1 && db.GetPlaylistTracks(pl.Id)[0].FilePath == moveB.NewPath,
                    "playlist membership survives file rename");
                Check(db.GetOverrides().TryGetValue(moveB.NewPath, out var movedOverride) && movedOverride.Artist == "Override Artist"
                      && !db.GetOverrides().ContainsKey(rowB.FilePath),
                    "overrides move to the new file path");
                Check(db.LoadQueueState().TrackPaths.SequenceEqual(new[] { moveB.NewPath }),
                    "saved queue paths update to the renamed file");

                // A subsequent normal scan sees one row at the new path with the same id (no duplicate, no lost favorite).
                {
                    var scannerDb = new DatabaseService(dbPath);
                    var scanner = new LibraryScannerService(scannerDb, new ArtworkService(Path.Combine(folder, "art")));
                    scanner.ScanFolderAsync(folder).GetAwaiter().GetResult();
                }
                var afterScan = db.GetAllTracks().Where(t => t.Id == rowB.Id).ToList();
                Check(afterScan.Count == 1 && afterScan[0].FilePath == moveB.NewPath && afterScan[0].IsFavorite
                      && db.GetAllTracks().Count(t => Path.GetFileName(t.FilePath).Contains("track-b", StringComparison.OrdinalIgnoreCase)) == 0,
                    "rescan after our rename keeps a single row with the same id and favorite");

                Execute(dbPath, "DELETE FROM track_overrides;", Array.Empty<(string, object)>());
                db.ClearOverrideFields(moveB.NewPath, true, true, true);
                Check(!db.GetOverrides().ContainsKey(moveB.NewPath), "clearing all override fields removes the override row");

                // Track number and cover overrides are separate from raw track columns and survive partial saves and recasing.
                var coverOverride = Path.Combine(folder, "library-only-cover.jpg");
                db.SaveOverride(moveB.NewPath, new DatabaseService.Override(null, null, null, TrackNumber: 7, CoverPath: coverOverride));
                db.SaveOverride(moveB.NewPath, new DatabaseService.Override("Partial Title", null, null));
                var freshOv = new DatabaseService(dbPath).GetOverrides()[moveB.NewPath];
                Check(freshOv.Title == "Partial Title" && freshOv.TrackNumber == 7 && freshOv.CoverPath == coverOverride,
                    "track number and cover overrides persist and survive partial saves");

                db.SaveOverride(moveB.NewPath, new DatabaseService.Override(null, null, null, TrackNumber: null, CoverPath: ""));
                var removedCoverOv = new DatabaseService(dbPath).GetOverrides()[moveB.NewPath];
                Check(removedCoverOv.CoverPath == "" && removedCoverOv.TrackNumber == 7,
                    "empty cover override string marks a removed cover without touching track number");

                db.ClearOverrideFields(moveB.NewPath, title: true, artist: false, album: false, trackNumber: true, cover: true);
                Check(!db.GetOverrides().ContainsKey(moveB.NewPath), "clearing track number and cover overrides prunes an otherwise empty override row");

                db.SaveOverride(moveB.NewPath, new DatabaseService.Override("Recase Title", null, null, TrackNumber: 4, CoverPath: coverOverride));
                var recasedPath = moveB.NewPath.ToUpperInvariant();
                db.UpdateTrackPathCasing(rowB.Id, moveB.NewPath, recasedPath);
                var recasedAll = db.GetOverrides();
                Check(recasedAll.TryGetValue(recasedPath, out var recaseOv) && recaseOv.TrackNumber == 4 && recaseOv.CoverPath == coverOverride
                      && recasedAll.Keys.Count(k => k.Equals(moveB.NewPath, StringComparison.OrdinalIgnoreCase)) == 1,
                    "path recasing carries track number and cover overrides");

                // Simulate an older database created before track_number / cover_path columns existed.
                var legacyPath = Path.Combine(folder, "legacy-overrides.db");
                var seedDb = new DatabaseService(legacyPath);
                seedDb.SaveOverride("legacy.mp3", new DatabaseService.Override("Legacy Title", null, null));
                Execute(legacyPath, "ALTER TABLE track_overrides DROP COLUMN cover_path;", Array.Empty<(string, object)>());
                Execute(legacyPath, "ALTER TABLE track_overrides DROP COLUMN track_number;", Array.Empty<(string, object)>());
                var migratedDb = new DatabaseService(legacyPath);
                var migrated = migratedDb.GetOverrides();
                migratedDb.SaveOverride("legacy.mp3", new DatabaseService.Override(null, null, null, TrackNumber: 2, CoverPath: "c.jpg"));
                Check(migrated.TryGetValue("legacy.mp3", out var legacyRow) && legacyRow.Title == "Legacy Title"
                      && migratedDb.GetOverrides()["legacy.mp3"].TrackNumber == 2,
                    "older track_overrides tables migrate in place and keep existing rows");
            }
        }

        private static string MakeTestPng(string folder, string fileName)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE6, 0xA2, 0x3C)), null, new Rect(0, 0, 64, 64));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)), null, new Rect(16, 16, 32, 32));
            }
            var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            var path = Path.Combine(folder, fileName);
            using (var fs = File.Create(path))
                encoder.Save(fs);
            return path;
        }

        /// <summary>Writes a structurally valid MPEG-1 Layer III stream (128 kbps, 44.1 kHz stereo,
        /// 417-byte frames) so TagLibSharp parses and rewrites real MPEG tags in tests.</summary>
        private static void WriteSyntheticMp3(string path, int frameCount = 220)
        {
            using var fs = File.Create(path);
            var frame = new byte[417];
            frame[0] = 0xFF;
            frame[1] = 0xFB; // MPEG-1 Layer III, no CRC
            frame[2] = 0x90; // 128 kbps, 44.1 kHz, no padding
            frame[3] = 0x00; // stereo
            for (var i = 0; i < frameCount; i++)
                fs.Write(frame, 0, frame.Length);
        }
    }
}
