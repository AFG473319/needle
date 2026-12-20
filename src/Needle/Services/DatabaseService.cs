using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using Microsoft.Data.Sqlite;
using Needle.Models;

namespace Needle.Services
{
    public sealed class DatabaseService
    {
        private readonly string _dbPath;
        private readonly string _connectionString;
        private readonly object _lock = new object();

        public string DataDirectory { get; }
        public string ArtworkCacheDirectory { get; }

        public DatabaseService() : this(null) { }

        internal DatabaseService(string? dbPath)
        {
            _dbPath = dbPath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Needle", "needle.db");
            DataDirectory = Path.GetDirectoryName(Path.GetFullPath(_dbPath))!;
            ArtworkCacheDirectory = Path.Combine(DataDirectory, "artwork");

            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(ArtworkCacheDirectory);
            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            InitializeSchema();
        }

        private SqliteConnection OpenConnection()
        {
            var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var pragma = conn.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
            return conn;
        }

        private void InitializeSchema()
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS tracks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    file_path TEXT NOT NULL UNIQUE,
    title TEXT NOT NULL,
    artist TEXT NOT NULL,
    album TEXT NOT NULL,
    folder_path TEXT NOT NULL,
    track_number INTEGER NOT NULL DEFAULT 0,
    duration_seconds REAL NOT NULL DEFAULT 0,
    file_size INTEGER NOT NULL DEFAULT 0,
    last_modified_utc TEXT NOT NULL,
    date_added_utc TEXT NOT NULL,
    artwork_path TEXT,
    is_favorite INTEGER NOT NULL DEFAULT 0,
    play_count INTEGER NOT NULL DEFAULT 0,
    isrc TEXT NOT NULL DEFAULT '',
    musicbrainz_recording_id TEXT NOT NULL DEFAULT '',
    musicbrainz_release_id TEXT NOT NULL DEFAULT ''
);

CREATE TABLE IF NOT EXISTS playlists (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    created_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS playlist_tracks (
    playlist_id INTEGER NOT NULL,
    track_id INTEGER NOT NULL,
    position INTEGER NOT NULL,
    PRIMARY KEY (playlist_id, track_id),
    FOREIGN KEY (playlist_id) REFERENCES playlists(id) ON DELETE CASCADE,
    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS play_history (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    track_path TEXT NOT NULL,
    title TEXT NOT NULL,
    artist TEXT NOT NULL,
    album TEXT NOT NULL,
    duration_seconds REAL NOT NULL,
    listened_seconds REAL NOT NULL,
    played_at_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT
);

CREATE TABLE IF NOT EXISTS queue_items (
    position INTEGER PRIMARY KEY,
    track_path TEXT NOT NULL
);

-- User edits and confirmed lookups; the tracks table keeps the raw tags, these win over them.
CREATE TABLE IF NOT EXISTS track_overrides (
    track_path TEXT PRIMARY KEY,
    title TEXT,
    artist TEXT,
    album TEXT
);

CREATE INDEX IF NOT EXISTS idx_tracks_album ON tracks(album);
CREATE INDEX IF NOT EXISTS idx_tracks_artist ON tracks(artist);
CREATE INDEX IF NOT EXISTS idx_tracks_folder ON tracks(folder_path);
CREATE INDEX IF NOT EXISTS idx_history_played_at ON play_history(played_at_utc);
";
                cmd.ExecuteNonQuery();

                // Databases created before tag IDs were stored gain the columns empty; the scanner refills them once.
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var probe = conn.CreateCommand())
                {
                    probe.CommandText = "PRAGMA table_info(tracks);";
                    using var reader = probe.ExecuteReader();
                    while (reader.Read())
                        columns.Add(reader.GetString(1));
                }
                foreach (var (name, ddl) in new[]
                {
                    ("isrc", "ALTER TABLE tracks ADD COLUMN isrc TEXT NOT NULL DEFAULT ''"),
                    ("musicbrainz_recording_id", "ALTER TABLE tracks ADD COLUMN musicbrainz_recording_id TEXT NOT NULL DEFAULT ''"),
                    ("musicbrainz_release_id", "ALTER TABLE tracks ADD COLUMN musicbrainz_release_id TEXT NOT NULL DEFAULT ''")
                })
                {
                    if (columns.Contains(name))
                        continue;
                    using var alter = conn.CreateCommand();
                    alter.CommandText = ddl;
                    alter.ExecuteNonQuery();
                }

                const int currentSchemaVersion = 1;
                var schemaVersion = 0;
                using (var versionCmd = conn.CreateCommand())
                {
                    versionCmd.CommandText = "PRAGMA user_version;";
                    schemaVersion = Convert.ToInt32(versionCmd.ExecuteScalar());
                }

                if (schemaVersion < currentSchemaVersion)
                {
                    BackupDatabaseFile(conn);
                    using var stamp = conn.CreateCommand();
                    stamp.CommandText = $"PRAGMA user_version = {currentSchemaVersion};";
                    stamp.ExecuteNonQuery();
                }
            }
        }

        private void BackupDatabaseFile(SqliteConnection conn)
        {
            try
            {
                using var checkpoint = conn.CreateCommand();
                checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                checkpoint.ExecuteNonQuery();

                if (File.Exists(_dbPath) && new FileInfo(_dbPath).Length > 0)
                    File.Copy(_dbPath, _dbPath + ".bak", overwrite: true);
            }
            catch
            {
                // The backup is best-effort; a failed copy must not stop the app from starting.
            }
        }

        public List<Track> GetAllTracks()
        {
            var result = new List<Track>();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT id, file_path, title, artist, album, folder_path, track_number,
       duration_seconds, file_size, last_modified_utc, date_added_utc,
       artwork_path, is_favorite, play_count, isrc, musicbrainz_recording_id, musicbrainz_release_id
FROM tracks
ORDER BY title COLLATE NOCASE ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(ReadTrack(reader));
                }
            }
            return result;
        }

        public Dictionary<string, (long Id, DateTime LastModifiedUtc, long FileSize, string? ArtworkPath)> GetExistingTrackIndex()
        {
            var map = new Dictionary<string, (long, DateTime, long, string?)>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id, file_path, last_modified_utc, file_size, artwork_path FROM tracks;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = reader.GetInt64(0);
                    var path = reader.GetString(1);
                    var modified = ParseUtc(reader.GetString(2));
                    var size = reader.GetInt64(3);
                    var art = reader.IsDBNull(4) ? null : reader.GetString(4);
                    map[path] = (id, modified, size, art);
                }
            }
            return map;
        }

        public void UpsertTracks(IEnumerable<Track> tracks)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
INSERT INTO tracks (
    file_path, title, artist, album, folder_path, track_number,
    duration_seconds, file_size, last_modified_utc, date_added_utc, artwork_path,
    isrc, musicbrainz_recording_id, musicbrainz_release_id
)
VALUES (
    $file_path, $title, $artist, $album, $folder_path, $track_number,
    $duration_seconds, $file_size, $last_modified_utc, $date_added_utc, $artwork_path,
    $isrc, $recording_id, $release_id
)
ON CONFLICT(file_path) DO UPDATE SET
    title = excluded.title,
    artist = excluded.artist,
    album = excluded.album,
    folder_path = excluded.folder_path,
    track_number = excluded.track_number,
    duration_seconds = excluded.duration_seconds,
    file_size = excluded.file_size,
    last_modified_utc = excluded.last_modified_utc,
    artwork_path = excluded.artwork_path,
    isrc = excluded.isrc,
    musicbrainz_recording_id = excluded.musicbrainz_recording_id,
    musicbrainz_release_id = excluded.musicbrainz_release_id;";

                var pPath = cmd.Parameters.Add("$file_path", SqliteType.Text);
                var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
                var pArtist = cmd.Parameters.Add("$artist", SqliteType.Text);
                var pAlbum = cmd.Parameters.Add("$album", SqliteType.Text);
                var pFolder = cmd.Parameters.Add("$folder_path", SqliteType.Text);
                var pTrackNum = cmd.Parameters.Add("$track_number", SqliteType.Integer);
                var pDuration = cmd.Parameters.Add("$duration_seconds", SqliteType.Real);
                var pSize = cmd.Parameters.Add("$file_size", SqliteType.Integer);
                var pMod = cmd.Parameters.Add("$last_modified_utc", SqliteType.Text);
                var pAdded = cmd.Parameters.Add("$date_added_utc", SqliteType.Text);
                var pArt = cmd.Parameters.Add("$artwork_path", SqliteType.Text);
                var pIsrc = cmd.Parameters.Add("$isrc", SqliteType.Text);
                var pRecordingId = cmd.Parameters.Add("$recording_id", SqliteType.Text);
                var pReleaseId = cmd.Parameters.Add("$release_id", SqliteType.Text);

                foreach (var t in tracks)
                {
                    pPath.Value = t.FilePath;
                    pTitle.Value = t.Title;
                    pArtist.Value = t.Artist;
                    pAlbum.Value = t.Album;
                    pFolder.Value = t.FolderPath;
                    pTrackNum.Value = t.TrackNumber;
                    pDuration.Value = t.DurationSeconds;
                    pSize.Value = t.FileSize;
                    pMod.Value = FormatUtc(t.LastModifiedUtc);
                    pAdded.Value = FormatUtc(t.DateAddedUtc == default ? DateTime.UtcNow : t.DateAddedUtc);
                    pArt.Value = (object?)t.ArtworkPath ?? DBNull.Value;
                    pIsrc.Value = t.Isrc ?? string.Empty;
                    pRecordingId.Value = t.MusicBrainzRecordingId ?? string.Empty;
                    pReleaseId.Value = t.MusicBrainzReleaseId ?? string.Empty;
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public void DeleteTracksByPaths(IEnumerable<string> paths)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM tracks WHERE file_path = $path;";
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                foreach (var p in paths)
                {
                    pPath.Value = p;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        public void SetFavorite(long trackId, bool isFavorite)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE tracks SET is_favorite = $fav WHERE id = $id;";
                cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
                cmd.Parameters.AddWithValue("$id", trackId);
                cmd.ExecuteNonQuery();
            }
        }

        public void RecordPlay(PlayHistoryEntry entry)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();

                using (var insert = conn.CreateCommand())
                {
                    insert.Transaction = tx;
                    insert.CommandText = @"
INSERT INTO play_history (
    track_path, title, artist, album, duration_seconds, listened_seconds, played_at_utc
)
VALUES (
    $track_path, $title, $artist, $album, $duration_seconds, $listened_seconds, $played_at_utc
);";
                    insert.Parameters.AddWithValue("$track_path", entry.TrackPath);
                    insert.Parameters.AddWithValue("$title", entry.Title);
                    insert.Parameters.AddWithValue("$artist", entry.Artist);
                    insert.Parameters.AddWithValue("$album", entry.Album);
                    insert.Parameters.AddWithValue("$duration_seconds", entry.DurationSeconds);
                    insert.Parameters.AddWithValue("$listened_seconds", entry.ListenedSeconds);
                    insert.Parameters.AddWithValue("$played_at_utc", FormatUtc(entry.PlayedAtUtc));
                    insert.ExecuteNonQuery();
                }

                using (var update = conn.CreateCommand())
                {
                    update.Transaction = tx;
                    update.CommandText = "UPDATE tracks SET play_count = play_count + 1 WHERE file_path = $path;";
                    update.Parameters.AddWithValue("$path", entry.TrackPath);
                    update.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public List<PlayHistoryEntry> GetPlayHistory(DateTime? startUtc = null, DateTime? endUtc = null)
        {
            var list = new List<PlayHistoryEntry>();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                if (startUtc.HasValue && endUtc.HasValue)
                {
                    cmd.CommandText = @"
SELECT id, track_path, title, artist, album, duration_seconds, listened_seconds, played_at_utc
FROM play_history
WHERE played_at_utc >= $start AND played_at_utc < $end
ORDER BY played_at_utc ASC;";
                    cmd.Parameters.AddWithValue("$start", FormatUtc(startUtc.Value));
                    cmd.Parameters.AddWithValue("$end", FormatUtc(endUtc.Value));
                }
                else
                {
                    cmd.CommandText = @"
SELECT id, track_path, title, artist, album, duration_seconds, listened_seconds, played_at_utc
FROM play_history
ORDER BY played_at_utc ASC;";
                }

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new PlayHistoryEntry
                    {
                        Id = reader.GetInt64(0),
                        TrackPath = reader.GetString(1),
                        Title = reader.GetString(2),
                        Artist = reader.GetString(3),
                        Album = reader.GetString(4),
                        DurationSeconds = reader.GetDouble(5),
                        ListenedSeconds = reader.GetDouble(6),
                        PlayedAtUtc = ParseUtc(reader.GetString(7))
                    });
                }
            }
            return list;
        }

        /// <summary>File paths ordered by how recently each one was played, newest first.</summary>
        public List<string> GetRecentlyPlayedPaths(int limit)
        {
            var paths = new List<string>();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT track_path, MAX(played_at_utc) AS last_played
FROM play_history
GROUP BY track_path
ORDER BY last_played DESC
LIMIT $limit;";
                cmd.Parameters.AddWithValue("$limit", limit);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    paths.Add(reader.GetString(0));
            }
            return paths;
        }

        public List<int> GetAvailableHistoryYears()
        {
            var years = new SortedSet<int> { DateTime.Now.Year };
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT DISTINCT played_at_utc FROM play_history;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var dt = ParseUtc(reader.GetString(0)).ToLocalTime();
                    years.Add(dt.Year);
                }
            }
            var list = new List<int>(years);
            list.Sort((a, b) => b.CompareTo(a));
            return list;
        }

        #region Playlists

        public List<Playlist> GetPlaylists()
        {
            var playlists = new List<Playlist>();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT p.id, p.name, p.created_utc,
       (SELECT COUNT(*) FROM playlist_tracks pt WHERE pt.playlist_id = p.id)
FROM playlists p
ORDER BY p.name COLLATE NOCASE ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    playlists.Add(new Playlist
                    {
                        Id = reader.GetInt64(0),
                        Name = reader.GetString(1),
                        CreatedUtc = ParseUtc(reader.GetString(2)),
                        TrackCount = reader.GetInt32(3)
                    });
                }
            }
            return playlists;
        }

        public Playlist CreatePlaylist(string name)
        {
            var now = DateTime.UtcNow;
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
INSERT INTO playlists (name, created_utc) VALUES ($name, $created);
SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$name", name.Trim());
                cmd.Parameters.AddWithValue("$created", FormatUtc(now));
                var id = Convert.ToInt64(cmd.ExecuteScalar());
                return new Playlist { Id = id, Name = name.Trim(), CreatedUtc = now, TrackCount = 0 };
            }
        }

        public void RenamePlaylist(long playlistId, string newName)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE playlists SET name = $name WHERE id = $id;";
                cmd.Parameters.AddWithValue("$name", newName.Trim());
                cmd.Parameters.AddWithValue("$id", playlistId);
                cmd.ExecuteNonQuery();
            }
        }

        public void DeletePlaylist(long playlistId)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM playlists WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", playlistId);
                cmd.ExecuteNonQuery();
            }
        }

        public List<Track> GetPlaylistTracks(long playlistId)
        {
            var list = new List<Track>();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT t.id, t.file_path, t.title, t.artist, t.album, t.folder_path, t.track_number,
       t.duration_seconds, t.file_size, t.last_modified_utc, t.date_added_utc,
       t.artwork_path, t.is_favorite, t.play_count, t.isrc, t.musicbrainz_recording_id, t.musicbrainz_release_id
FROM playlist_tracks pt
INNER JOIN tracks t ON t.id = pt.track_id
WHERE pt.playlist_id = $pid
ORDER BY pt.position ASC;";
                cmd.Parameters.AddWithValue("$pid", playlistId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(ReadTrack(reader));
                }
            }
            return list;
        }

        public void AddTrackToPlaylist(long playlistId, long trackId)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
INSERT OR IGNORE INTO playlist_tracks (playlist_id, track_id, position)
VALUES (
    $pid,
    $tid,
    COALESCE((SELECT MAX(position) + 1 FROM playlist_tracks WHERE playlist_id = $pid), 0)
);";
                cmd.Parameters.AddWithValue("$pid", playlistId);
                cmd.Parameters.AddWithValue("$tid", trackId);
                cmd.ExecuteNonQuery();
            }
        }

        public void RemoveTrackFromPlaylist(long playlistId, long trackId)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $pid AND track_id = $tid;";
                cmd.Parameters.AddWithValue("$pid", playlistId);
                cmd.Parameters.AddWithValue("$tid", trackId);
                cmd.ExecuteNonQuery();
            }
        }

        public void ReplacePlaylistOrder(long playlistId, IReadOnlyList<long> orderedTrackIds)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $pid;";
                    del.Parameters.AddWithValue("$pid", playlistId);
                    del.ExecuteNonQuery();
                }

                using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO playlist_tracks (playlist_id, track_id, position) VALUES ($pid, $tid, $pos);";
                    var pPid = ins.Parameters.Add("$pid", SqliteType.Integer);
                    var pTid = ins.Parameters.Add("$tid", SqliteType.Integer);
                    var pPos = ins.Parameters.Add("$pos", SqliteType.Integer);
                    pPid.Value = playlistId;
                    for (int i = 0; i < orderedTrackIds.Count; i++)
                    {
                        pTid.Value = orderedTrackIds[i];
                        pPos.Value = i;
                        ins.ExecuteNonQuery();
                    }
                }
                tx.Commit();
            }
        }

        #endregion

        #region Settings & Queue State

        public AppSettings LoadSettings()
        {
            var s = new AppSettings();
            var raw = GetAllSettings();
            if (raw.TryGetValue("music_folder", out var folder)) s.MusicFolder = folder;
            if (raw.TryGetValue("volume", out var vol) && double.TryParse(vol, NumberStyles.Float, CultureInfo.InvariantCulture, out var vd))
                s.Volume = Math.Clamp(vd, 0, 1);
            if (raw.TryGetValue("is_muted", out var muted)) s.IsMuted = muted == "1";
            if (raw.TryGetValue("is_shuffle", out var shuffle)) s.IsShuffle = shuffle == "1";
            if (raw.TryGetValue("repeat_mode", out var rep) && int.TryParse(rep, out var ri) && Enum.IsDefined(typeof(RepeatMode), ri))
                s.RepeatMode = (RepeatMode)ri;
            if (raw.TryGetValue("minimize_to_tray", out var mtt)) s.MinimizeToTray = mtt == "1";
            if (raw.TryGetValue("close_to_tray", out var ctt)) s.CloseToTray = ctt == "1";
            if (raw.TryGetValue("watch_folder", out var wf)) s.WatchFolderChanges = wf == "1";
            if (raw.TryGetValue("sort_field", out var sf) && int.TryParse(sf, out var sfi) && Enum.IsDefined(typeof(SortField), sfi))
                s.SortField = (SortField)sfi;
            if (raw.TryGetValue("sort_asc", out var sa)) s.SortAscending = sa != "0";
            if (raw.TryGetValue("clean_metadata", out var cm)) s.CleanMetadata = cm != "0";
            if (raw.TryGetValue("watermark_blocklist", out var wb)) s.WatermarkBlocklist = wb;
            if (raw.TryGetValue("proxy_address", out var px)) s.ProxyAddress = px;
            if (raw.TryGetValue("window_left", out var wl) && double.TryParse(wl, NumberStyles.Float, CultureInfo.InvariantCulture, out var wld) && double.IsFinite(wld))
                s.WindowLeft = wld;
            if (raw.TryGetValue("window_top", out var wt) && double.TryParse(wt, NumberStyles.Float, CultureInfo.InvariantCulture, out var wtd) && double.IsFinite(wtd))
                s.WindowTop = wtd;
            if (raw.TryGetValue("window_width", out var ww) && double.TryParse(ww, NumberStyles.Float, CultureInfo.InvariantCulture, out var wwd) && double.IsFinite(wwd) && wwd > 0)
                s.WindowWidth = wwd;
            if (raw.TryGetValue("window_height", out var wh) && double.TryParse(wh, NumberStyles.Float, CultureInfo.InvariantCulture, out var whd) && double.IsFinite(whd) && whd > 0)
                s.WindowHeight = whd;
            if (raw.TryGetValue("window_maximized", out var wm)) s.WindowIsMaximized = wm == "1";
            return s;
        }

        public void SaveSettings(AppSettings s)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();

                UpsertSettingInTx(conn, tx, "music_folder", s.MusicFolder ?? string.Empty);
                UpsertSettingInTx(conn, tx, "volume", s.Volume.ToString("0.000", CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "is_muted", s.IsMuted ? "1" : "0");
                UpsertSettingInTx(conn, tx, "is_shuffle", s.IsShuffle ? "1" : "0");
                UpsertSettingInTx(conn, tx, "repeat_mode", ((int)s.RepeatMode).ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "minimize_to_tray", s.MinimizeToTray ? "1" : "0");
                UpsertSettingInTx(conn, tx, "close_to_tray", s.CloseToTray ? "1" : "0");
                UpsertSettingInTx(conn, tx, "watch_folder", s.WatchFolderChanges ? "1" : "0");
                UpsertSettingInTx(conn, tx, "sort_field", ((int)s.SortField).ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "sort_asc", s.SortAscending ? "1" : "0");
                UpsertSettingInTx(conn, tx, "clean_metadata", s.CleanMetadata ? "1" : "0");
                UpsertSettingInTx(conn, tx, "watermark_blocklist", s.WatermarkBlocklist ?? string.Empty);
                UpsertSettingInTx(conn, tx, "proxy_address", s.ProxyAddress ?? string.Empty);
                UpsertSettingInTx(conn, tx, "window_left", s.WindowLeft?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty);
                UpsertSettingInTx(conn, tx, "window_top", s.WindowTop?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty);
                UpsertSettingInTx(conn, tx, "window_width", s.WindowWidth?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty);
                UpsertSettingInTx(conn, tx, "window_height", s.WindowHeight?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty);
                UpsertSettingInTx(conn, tx, "window_maximized", s.WindowIsMaximized ? "1" : "0");

                tx.Commit();
            }
        }

        public QueueState LoadQueueState()
        {
            var state = new QueueState();
            lock (_lock)
            {
                using var conn = OpenConnection();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT track_path FROM queue_items ORDER BY position ASC;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        state.TrackPaths.Add(reader.GetString(0));
                    }
                }
            }

            var raw = GetAllSettings();
            if (raw.TryGetValue("queue_index", out var idx) && int.TryParse(idx, out var iVal))
                state.CurrentIndex = iVal;
            if (raw.TryGetValue("queue_position", out var pos) && double.TryParse(pos, NumberStyles.Float, CultureInfo.InvariantCulture, out var dVal))
                state.PositionSeconds = Math.Max(0, dVal);
            return state;
        }

        public void SaveQueueState(IReadOnlyList<string> trackPaths, int currentIndex, double positionSeconds)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM queue_items;";
                    del.ExecuteNonQuery();
                }

                using (var ins = conn.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO queue_items (position, track_path) VALUES ($pos, $path);";
                    var pPos = ins.Parameters.Add("$pos", SqliteType.Integer);
                    var pPath = ins.Parameters.Add("$path", SqliteType.Text);
                    for (int i = 0; i < trackPaths.Count; i++)
                    {
                        pPos.Value = i;
                        pPath.Value = trackPaths[i];
                        ins.ExecuteNonQuery();
                    }
                }

                UpsertSettingInTx(conn, tx, "queue_index", currentIndex.ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "queue_position", Math.Max(0, positionSeconds).ToString("0.00", CultureInfo.InvariantCulture));
                tx.Commit();
            }
        }

        public void SaveQueuePosition(int currentIndex, double positionSeconds)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                UpsertSettingInTx(conn, tx, "queue_index", currentIndex.ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "queue_position", Math.Max(0, positionSeconds).ToString("0.00", CultureInfo.InvariantCulture));
                tx.Commit();
            }
        }

        #region Metadata overrides

        public sealed record Override(string Title, string Artist, string Album);

        public Dictionary<string, Override> GetOverrides()
        {
            var dict = new Dictionary<string, Override>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT track_path, title, artist, album FROM track_overrides;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var path = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                    dict[path] = new Override(
                        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
                }
            }
            return dict;
        }

        /// <summary>Saves the three fields for one track; a null row removes the override.</summary>
        public void SaveOverride(string trackPath, Override? value)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM track_overrides WHERE track_path = $path;";
                    del.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
                    del.ExecuteNonQuery();
                }
                if (value != null)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO track_overrides (track_path, title, artist, album) VALUES ($path, $title, $artist, $album);";
                    ins.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
                    ins.Parameters.AddWithValue("$title", value.Title ?? string.Empty);
                    ins.Parameters.AddWithValue("$artist", value.Artist ?? string.Empty);
                    ins.Parameters.AddWithValue("$album", value.Album ?? string.Empty);
                    ins.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        /// <summary>Points tracks at a new cover image (used after an online lookup).</summary>
        public void SetArtworkPath(string trackPath, string? artworkPath)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE tracks SET artwork_path = $art WHERE file_path = $path;";
                cmd.Parameters.AddWithValue("$art", (object?)artworkPath ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$path", trackPath);
                cmd.ExecuteNonQuery();
            }
        }

        #endregion

        /// <summary>Image files chosen for artists, keyed by artist name.</summary>
        public Dictionary<string, string> GetArtistImages()
        {
            var raw = GetAllSettings();
            return System.Linq.Enumerable.Where(raw,kv => kv.Key.StartsWith("artist_image:", StringComparison.OrdinalIgnoreCase))
                       .ToDictionary(kv => kv.Key.Substring("artist_image:".Length), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        }

        public void SetArtistImage(string artist, string? path)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                if (string.IsNullOrEmpty(path))
                {
                    cmd.CommandText = "DELETE FROM settings WHERE key = $key;";
                    cmd.Parameters.AddWithValue("$key", "artist_image:" + artist);
                }
                else
                {
                    cmd.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = $value;";
                    cmd.Parameters.AddWithValue("$key", "artist_image:" + artist);
                    cmd.Parameters.AddWithValue("$value", path);
                }
                cmd.ExecuteNonQuery();
            }
        }

        private Dictionary<string, string> GetAllSettings()
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT key, value FROM settings;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    dict[reader.GetString(0)] = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                }
            }
            return dict;
        }

        public string GetSettingValue(string key)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
                cmd.Parameters.AddWithValue("$key", key);
                var value = cmd.ExecuteScalar();
                return value == null || value == DBNull.Value ? string.Empty : (string)value;
            }
        }

        public void SetSettingValue(string key, string value) => SetSetting(key, value);

        private void SetSetting(string key, string value)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                UpsertSettingInTx(conn, tx, key, value);
                tx.Commit();
            }
        }

        private static void UpsertSettingInTx(SqliteConnection conn, SqliteTransaction tx, string key, string value)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
INSERT INTO settings (key, value) VALUES ($k, $v)
ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }

        #endregion

        private static Track ReadTrack(SqliteDataReader r)
        {
            return new Track
            {
                Id = r.GetInt64(0),
                FilePath = r.GetString(1),
                Title = r.GetString(2),
                Artist = r.GetString(3),
                Album = r.GetString(4),
                FolderPath = r.GetString(5),
                TrackNumber = r.GetInt32(6),
                DurationSeconds = r.GetDouble(7),
                FileSize = r.GetInt64(8),
                LastModifiedUtc = ParseUtc(r.GetString(9)),
                DateAddedUtc = ParseUtc(r.GetString(10)),
                ArtworkPath = r.IsDBNull(11) ? null : r.GetString(11),
                IsFavorite = r.GetInt32(12) == 1,
                PlayCount = r.GetInt32(13),
                Isrc = r.IsDBNull(14) ? string.Empty : r.GetString(14),
                MusicBrainzRecordingId = r.IsDBNull(15) ? string.Empty : r.GetString(15),
                MusicBrainzReleaseId = r.IsDBNull(16) ? string.Empty : r.GetString(16)
            };
        }

        private static string FormatUtc(DateTime dt) =>
            dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        private static DateTime ParseUtc(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
                ? dt
                : DateTime.UtcNow;
    }
}
