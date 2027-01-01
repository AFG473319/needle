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

        /// <summary>Set when startup had to recover from a backup or quarantine a damaged database,
        /// so the UI can tell the user what happened to their library.</summary>
        public string? RecoveryNotice { get; private set; }

        /// <summary>Why the most recent backup attempt failed, or null when it succeeded.</summary>
        public string? LastBackupError { get; private set; }
        public DateTime? LastBackupUtc { get; private set; }

        public string BackupPath => _dbPath + ".bak";
        public bool BackupExists => File.Exists(BackupPath);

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
                Cache = SqliteCacheMode.Shared,
                Pooling = false
            }.ToString();

            var dbFileExists = File.Exists(_dbPath);
            var dbExisted = dbFileExists && new FileInfo(_dbPath).Length > 0;
            // A crash or a full disk can leave a valid but zero-length main database file while
            // committed frames still sit in -wal. Try normal SQLite WAL recovery on the live file
            // before falling back to the backup, so recent favorites/history/queue are not lost.
            // A deleted or quarantined main file is restored from the backup too, instead of
            // silently starting an empty library.
            if (!dbExisted)
            {
                if (dbFileExists && TryRecoverLiveDatabase())
                    dbExisted = true;
                else if (TryRestoreBackup())
                    dbExisted = true;
            }
            try
            {
                // A database with a valid header can still contain damaged pages; catch that on
                // startup instead of failing mid-session on an arbitrary read or write.
                if (dbExisted && !LiveDatabaseIntact())
                {
                    if (TryRestoreBackup())
                        dbExisted = true;
                    else
                        dbExisted = !QuarantineDamagedDatabase();
                }
                InitializeSchema(dbExisted);
            }
            catch (Exception ex) when (IsRecoverableSchemaFailure(ex))
            {
                if (!TryRestoreBackup())
                    throw;
                InitializeSchema(dbExisted: true);
            }
        }

        private static bool IsRecoverableSchemaFailure(Exception ex)
        {
            if (ex is SqliteException)
            {
                var message = ex.Message;
                return message.Contains("no such column", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("malformed", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("not a database", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("database disk image is malformed", StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        /// <summary>True when the live database passes a quick integrity check.</summary>
        private bool LiveDatabaseIntact()
        {
            try
            {
                using var conn = OpenConnection();
                using var check = conn.CreateCommand();
                check.CommandText = "PRAGMA quick_check;";
                return string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Moves a damaged database and its WAL sidecars aside under a timestamped name
        /// so a fresh one can be created without destroying the evidence. Returns true when the
        /// damaged files were moved.</summary>
        private bool QuarantineDamagedDatabase()
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            try
            {
                try { SqliteConnection.ClearAllPools(); } catch { }
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var path = _dbPath + suffix;
                    if (!File.Exists(path))
                        continue;
                    File.Move(path, _dbPath + ".corrupt." + stamp + suffix, overwrite: true);
                }
                RecoveryNotice = "The library database was damaged and has been set aside. A fresh library was created; a backup copy was kept next to it.";
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryRestoreBackup()
        {
            var backupPath = BackupPath;
            if (!File.Exists(backupPath))
                return false;

            var tempPath = _dbPath + ".restore-tmp";
            var movedAside = new List<(string Live, string Broken)>();
            try
            {
                File.Copy(backupPath, tempPath, overwrite: true);
                if (!BackupUsable(tempPath, thorough: true))
                {
                    try { File.Delete(tempPath); } catch { }
                    return false;
                }

                // Pooled handles would keep the live files (or the staged copy) open and
                // defeat the moves below; our connections are unpooled, this is a belt-and-braces sweep.
                try { SqliteConnection.ClearAllPools(); } catch { }

                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var path = _dbPath + suffix;
                    if (!File.Exists(path))
                        continue;
                    var brokenPath = _dbPath + ".broken" + suffix;
                    if (File.Exists(brokenPath))
                        brokenPath = _dbPath + ".broken." + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + suffix;
                    File.Move(path, brokenPath, overwrite: true);
                    movedAside.Add((path, brokenPath));
                }

                File.Move(tempPath, _dbPath, overwrite: true);
                RecoveryNotice = "The library was restored from the last backup.";
                return true;
            }
            catch
            {
                // Roll back each moved-aside file independently, the main database first,
                // so one locked sidecar cannot strand the whole library without a live DB file.
                foreach (var (live, broken) in movedAside.OrderBy(m => m.Live == _dbPath ? 0 : 1))
                {
                    try
                    {
                        if (File.Exists(broken))
                            File.Move(broken, live, overwrite: true);
                    }
                    catch { }
                }
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
        }

        /// <summary>Opens the live database normally to give SQLite a chance to replay a valid -wal
        /// before deciding the main file is beyond repair and falling back to the backup. A WAL is
        /// only worth keeping when it carries real rows — tracks may legitimately be empty.</summary>
        private bool TryRecoverLiveDatabase()
        {
            var walPath = _dbPath + "-wal";
            try
            {
                if (!File.Exists(walPath) || new FileInfo(walPath).Length == 0)
                    return false;
                using var conn = OpenConnection();
                using var check = conn.CreateCommand();
                check.CommandText = "PRAGMA integrity_check;";
                if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
                    return false;
                using var rows = conn.CreateCommand();
                rows.CommandText = @"SELECT (SELECT COUNT(*) FROM tracks)
                                   + (SELECT COUNT(*) FROM playlists)
                                   + (SELECT COUNT(*) FROM play_history)
                                   + (SELECT COUNT(*) FROM settings);";
                return Convert.ToInt64(rows.ExecuteScalar()) > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>A backup is usable only when it passes an integrity check, carries the core
        /// tables and does not come from a newer schema version than this build understands.
        /// Restoring an incompatible backup would leave the app unable to start.</summary>
        private static bool BackupUsable(string path, bool thorough = false)
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                };
                using var conn = new SqliteConnection(builder.ToString());
                conn.Open();
                using (var check = conn.CreateCommand())
                {
                    check.CommandText = thorough ? "PRAGMA integrity_check;" : "PRAGMA quick_check;";
                    if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                using (var version = conn.CreateCommand())
                {
                    version.CommandText = "PRAGMA user_version;";
                    if (Convert.ToInt32(version.ExecuteScalar()) > CurrentSchemaVersion)
                        return false;
                }
                using (var tables = conn.CreateCommand())
                {
                    tables.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'tracks';";
                    return Convert.ToInt64(tables.ExecuteScalar()) > 0;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>True only when the live database itself is intact and still holds a library.
        /// Used before overwriting the backup so an empty or damaged file cannot destroy good data.</summary>
        private bool LiveDatabaseHealthy(SqliteConnection conn)
        {
            try
            {
                using var check = conn.CreateCommand();
                check.CommandText = "PRAGMA integrity_check;";
                if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
                    return false;

                using var count = conn.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM tracks;";
                return Convert.ToInt64(count.ExecuteScalar()) > 0;
            }
            catch
            {
                return false;
            }
        }

        private SqliteConnection OpenConnection()
        {
            var conn = new SqliteConnection(_connectionString);
            try
            {
                conn.Open();
                conn.CreateCollation("UNICASE", (a, b) => string.Compare(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                using var pragma = conn.CreateCommand();
                // journal_mode is persisted in the database header, so it is set once when the
                // schema is initialized instead of on every short-lived connection.
                pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
                pragma.ExecuteNonQuery();
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        private const int CurrentSchemaVersion = 4;
        private static readonly double MaxSeconds = TimeSpan.MaxValue.TotalSeconds - 1;

        /// <summary>Database values that came from tags or an old build can be NaN/Infinity; SQLite
        /// rejects those outright, so normalize them before writing.</summary>
        private static double FiniteSeconds(double value)
            => double.IsFinite(value) && value > 0 ? Math.Min(value, MaxSeconds) : 0;

        private void InitializeSchema(bool dbExisted)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using (var wal = conn.CreateCommand())
                {
                    wal.CommandText = "PRAGMA journal_mode=WAL;";
                    wal.ExecuteNonQuery();
                }

                var schemaVersion = 0;
                using (var versionCmd = conn.CreateCommand())
                {
                    versionCmd.CommandText = "PRAGMA user_version;";
                    schemaVersion = Convert.ToInt32(versionCmd.ExecuteScalar());
                }

                if (schemaVersion > CurrentSchemaVersion)
                    throw new InvalidOperationException($"SCHEMA_VERSION_NEWER: database schema version {schemaVersion} is newer than supported version {CurrentSchemaVersion}.");

                if (schemaVersion < CurrentSchemaVersion && dbExisted && LiveDatabaseHealthy(conn))
                    BackupDatabaseFile(conn);

                // Schema creation, column additions, data migration and the version stamp all
                // run in one transaction, so a crash or full disk cannot leave a half-migrated
                // schema behind.
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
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
    musicbrainz_release_id TEXT NOT NULL DEFAULT '',
    loudness_rms_db REAL,
    loudness_peak_db REAL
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
    album TEXT,
    track_number INTEGER,
    cover_path TEXT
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
                    probe.Transaction = tx;
                    probe.CommandText = "PRAGMA table_info(tracks);";
                    using var reader = probe.ExecuteReader();
                    while (reader.Read())
                        columns.Add(reader.GetString(1));
                }
                foreach (var (name, ddl) in new[]
                {
                    ("isrc", "ALTER TABLE tracks ADD COLUMN isrc TEXT NOT NULL DEFAULT ''"),
                    ("musicbrainz_recording_id", "ALTER TABLE tracks ADD COLUMN musicbrainz_recording_id TEXT NOT NULL DEFAULT ''"),
                    ("musicbrainz_release_id", "ALTER TABLE tracks ADD COLUMN musicbrainz_release_id TEXT NOT NULL DEFAULT ''"),
                    ("loudness_rms_db", "ALTER TABLE tracks ADD COLUMN loudness_rms_db REAL"),
                    ("loudness_peak_db", "ALTER TABLE tracks ADD COLUMN loudness_peak_db REAL")
                })
                {
                    if (columns.Contains(name))
                        continue;
                    using var alter = conn.CreateCommand();
                    alter.Transaction = tx;
                    alter.CommandText = ddl;
                    alter.ExecuteNonQuery();
                }

                var overrideColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var overrideProbe = conn.CreateCommand())
                {
                    overrideProbe.Transaction = tx;
                    overrideProbe.CommandText = "PRAGMA table_info(track_overrides);";
                    using var reader = overrideProbe.ExecuteReader();
                    while (reader.Read())
                        overrideColumns.Add(reader.GetString(1));
                }
                foreach (var (name, ddl) in new[]
                {
                    ("track_number", "ALTER TABLE track_overrides ADD COLUMN track_number INTEGER"),
                    ("cover_path", "ALTER TABLE track_overrides ADD COLUMN cover_path TEXT")
                })
                {
                    if (overrideColumns.Contains(name))
                        continue;
                    using var alter = conn.CreateCommand();
                    alter.Transaction = tx;
                    alter.CommandText = ddl;
                    alter.ExecuteNonQuery();
                }

                if (schemaVersion < CurrentSchemaVersion)
                {
                    // v4: loudness is now measured with channel powers summed, so older values are
                    // stale; clear them and let normalization re-measure those songs in the background.
                    // The pre-migration backup taken above keeps the old measurements recoverable.
                    if (schemaVersion < 4)
                    {
                        using var clear = conn.CreateCommand();
                        clear.Transaction = tx;
                        clear.CommandText = "UPDATE tracks SET loudness_rms_db = NULL, loudness_peak_db = NULL;";
                        clear.ExecuteNonQuery();
                    }
                    HealCaseDuplicates(conn, tx);
                    using var stamp = conn.CreateCommand();
                    stamp.Transaction = tx;
                    stamp.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
                    stamp.ExecuteNonQuery();
                }
                else
                {
                    // A v2 database can still hold case-duplicate pairs (created by older
                    // builds or restored from a backup); healing is a no-op when there are none.
                    if (dbExisted)
                        HealCaseDuplicates(conn, tx);
                }

                tx.Commit();

                if (schemaVersion >= CurrentSchemaVersion && dbExisted && IsBackupStale() && LiveDatabaseHealthy(conn))
                    BackupDatabaseFile(conn);
            }
        }

        private bool IsBackupStale()
        {
            var backupPath = BackupPath;
            if (!File.Exists(backupPath))
                return true;
            // A corrupt or incompatible backup must be replaced, not kept and trusted on restore.
            if (!BackupUsable(backupPath))
                return true;
            try { return (DateTime.UtcNow - File.GetLastWriteTimeUtc(backupPath)) > TimeSpan.FromHours(24); }
            catch { return false; }
        }

        /// <summary>Creates a fresh verified snapshot of the library now. Used before destructive
        /// operations and on clean shutdown when the backup is stale.</summary>
        public bool BackupNow(string? reason = null)
        {
            lock (_lock)
            {
                try
                {
                    using var conn = OpenConnection();
                    return BackupDatabaseFile(conn, reason);
                }
                catch (Exception ex)
                {
                    LastBackupError = ex.Message;
                    return false;
                }
            }
        }

        /// <summary>Refreshes the backup when it is missing, corrupt or older than a day.</summary>
        public bool BackupIfStale()
        {
            lock (_lock)
            {
                try
                {
                    using var conn = OpenConnection();
                    if (!IsBackupStale() || !LiveDatabaseHealthy(conn))
                        return false;
                    return BackupDatabaseFile(conn);
                }
                catch (Exception ex)
                {
                    LastBackupError = ex.Message;
                    return false;
                }
            }
        }

        private static void HealCaseDuplicates(SqliteConnection conn, SqliteTransaction? existingTx = null)
        {
            var groups = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = existingTx;
                cmd.CommandText = "SELECT file_path FROM tracks GROUP BY file_path COLLATE UNICASE HAVING COUNT(*) > 1;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    groups.Add(DbStr(reader, 0));
            }

            if (groups.Count == 0)
                return;

            var tx = existingTx ?? conn.BeginTransaction();
            try
            {
                foreach (var groupPath in groups)
                    MergeCaseDuplicateTracks(conn, tx, groupPath);
                if (existingTx == null)
                    tx.Commit();
            }
            finally
            {
                if (existingTx == null)
                    tx.Dispose();
            }
        }

        private static void MergeCaseDuplicateTracks(SqliteConnection conn, SqliteTransaction tx, string groupPath)
        {
            var rows = new List<(long Id, string Path, bool Fav, long Plays, double? Rms, double? Peak,
                string? Artwork, string Isrc, string RecordingId, string ReleaseId, string DateAdded)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"SELECT id, file_path, is_favorite, play_count, loudness_rms_db, loudness_peak_db,
       artwork_path, isrc, musicbrainz_recording_id, musicbrainz_release_id, date_added_utc
FROM tracks WHERE file_path = $path COLLATE UNICASE ORDER BY id ASC;";
                cmd.Parameters.AddWithValue("$path", groupPath);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add((DbLong(r, 0), DbStr(r, 1), DbInt(r, 2) == 1, DbLong(r, 3), DbNullableDouble(r, 4), DbNullableDouble(r, 5),
                        r.IsDBNull(6) ? null : r.GetString(6), DbStr(r, 7), DbStr(r, 8), DbStr(r, 9), DbStr(r, 10)));
            }

            if (rows.Count <= 1)
                return;

            var keeper = rows[0];
            var mergedFav = rows.Any(r => r.Fav);
            var mergedPlays = rows.Max(r => r.Plays);

            // Keep every override field from every duplicate, not just one whole row: the
            // keeper's own casing wins field by field, then each duplicate's own casing,
            // then any remaining casing variant.
            var groupOverrides = new List<(string Path, Override Values)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT " + OverrideSelectColumns + " FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                cmd.Parameters.AddWithValue("$path", keeper.Path);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    groupOverrides.Add((DbStr(r, 0), ReadOverrideRow(r, 1)));
            }
            var orderedOverrides = groupOverrides
                .OrderBy(o => string.Equals(o.Path, keeper.Path, StringComparison.Ordinal) ? 0
                    : rows.Skip(1).Any(d => string.Equals(d.Path, o.Path, StringComparison.Ordinal)) ? 1 : 2)
                .ToList();
            Override? mergedOverride = null;
            foreach (var (_, values) in orderedOverrides)
                mergedOverride = CombineOverrides(mergedOverride, values);

            foreach (var dup in rows.Skip(1))
            {
                var affectedPlaylists = new List<long>();
                using (var listCmd = conn.CreateCommand())
                {
                    listCmd.Transaction = tx;
                    listCmd.CommandText = "SELECT playlist_id FROM playlist_tracks WHERE track_id = $tid;";
                    listCmd.Parameters.AddWithValue("$tid", dup.Id);
                    using var r = listCmd.ExecuteReader();
                    while (r.Read())
                        affectedPlaylists.Add(DbLong(r, 0));
                }

                using (var dedupe = conn.CreateCommand())
                {
                    dedupe.Transaction = tx;
                    dedupe.CommandText = "DELETE FROM playlist_tracks WHERE track_id = $new AND playlist_id IN (SELECT playlist_id FROM playlist_tracks WHERE track_id = $old);";
                    dedupe.Parameters.AddWithValue("$new", keeper.Id);
                    dedupe.Parameters.AddWithValue("$old", dup.Id);
                    dedupe.ExecuteNonQuery();
                }

                using (var repoint = conn.CreateCommand())
                {
                    repoint.Transaction = tx;
                    repoint.CommandText = "UPDATE playlist_tracks SET track_id = $new WHERE track_id = $old;";
                    repoint.Parameters.AddWithValue("$new", keeper.Id);
                    repoint.Parameters.AddWithValue("$old", dup.Id);
                    repoint.ExecuteNonQuery();
                }

                foreach (var playlistId in affectedPlaylists)
                    RenumberPlaylist(conn, tx, playlistId);

                using (var aux = conn.CreateCommand())
                {
                    aux.Transaction = tx;
                    aux.CommandText = "UPDATE queue_items SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                    aux.Parameters.AddWithValue("$new", keeper.Path);
                    aux.Parameters.AddWithValue("$old", dup.Path);
                    aux.ExecuteNonQuery();
                }

                using (var aux = conn.CreateCommand())
                {
                    aux.Transaction = tx;
                    aux.CommandText = "UPDATE play_history SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                    aux.Parameters.AddWithValue("$new", keeper.Path);
                    aux.Parameters.AddWithValue("$old", dup.Path);
                    aux.ExecuteNonQuery();
                }

                using (var delOverride = conn.CreateCommand())
                {
                    delOverride.Transaction = tx;
                    delOverride.CommandText = "DELETE FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                    delOverride.Parameters.AddWithValue("$path", dup.Path);
                    delOverride.ExecuteNonQuery();
                }

                using (var delTrack = conn.CreateCommand())
                {
                    delTrack.Transaction = tx;
                    delTrack.CommandText = "DELETE FROM tracks WHERE id = $id;";
                    delTrack.Parameters.AddWithValue("$id", dup.Id);
                    delTrack.ExecuteNonQuery();
                }
            }

            // Same file under two casings: whichever row holds each piece of data can stand
            // in for the keeper, so a duplicate's cover, IDs or earlier added-date survive.
            var mergedRms = keeper.Rms ?? rows.FirstOrDefault(r => r.Rms != null && r.Peak != null).Rms;
            var mergedPeak = keeper.Peak ?? rows.FirstOrDefault(r => r.Rms != null && r.Peak != null).Peak;
            var mergedArtwork = keeper.Artwork ?? rows.Select(r => r.Artwork).FirstOrDefault(a => !string.IsNullOrEmpty(a));
            var mergedIsrc = !string.IsNullOrWhiteSpace(keeper.Isrc) ? keeper.Isrc : rows.Select(r => r.Isrc).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
            var mergedRecordingId = !string.IsNullOrWhiteSpace(keeper.RecordingId) ? keeper.RecordingId : rows.Select(r => r.RecordingId).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
            var mergedReleaseId = !string.IsNullOrWhiteSpace(keeper.ReleaseId) ? keeper.ReleaseId : rows.Select(r => r.ReleaseId).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
            var mergedDateAdded = rows.Select(r => r.DateAdded).Where(v => !string.IsNullOrWhiteSpace(v)).OrderBy(v => v, StringComparer.Ordinal).FirstOrDefault() ?? keeper.DateAdded;
            using (var merge = conn.CreateCommand())
            {
                merge.Transaction = tx;
                merge.CommandText = @"UPDATE tracks
SET is_favorite = $fav, play_count = $plays, loudness_rms_db = $rms, loudness_peak_db = $peak,
    artwork_path = $art, isrc = $isrc, musicbrainz_recording_id = $rid, musicbrainz_release_id = $rel,
    date_added_utc = $added
WHERE id = $id;";
                merge.Parameters.AddWithValue("$fav", mergedFav ? 1 : 0);
                merge.Parameters.AddWithValue("$plays", mergedPlays);
                merge.Parameters.AddWithValue("$rms", (object?)mergedRms ?? DBNull.Value);
                merge.Parameters.AddWithValue("$peak", (object?)mergedPeak ?? DBNull.Value);
                merge.Parameters.AddWithValue("$art", (object?)mergedArtwork ?? DBNull.Value);
                merge.Parameters.AddWithValue("$isrc", mergedIsrc);
                merge.Parameters.AddWithValue("$rid", mergedRecordingId);
                merge.Parameters.AddWithValue("$rel", mergedReleaseId);
                merge.Parameters.AddWithValue("$added", mergedDateAdded);
                merge.Parameters.AddWithValue("$id", keeper.Id);
                merge.ExecuteNonQuery();
            }

            if (mergedOverride != null)
                InsertOverrideRow(conn, tx, keeper.Path, mergedOverride, replaceExisting: true);
        }

        private static Override? CombineOverrides(Override? first, Override? second)
        {
            if (first == null) return second;
            if (second == null) return first;
            return new Override(
                first.Title ?? second.Title,
                first.Artist ?? second.Artist,
                first.Album ?? second.Album,
                first.TrackNumber ?? second.TrackNumber,
                first.CoverPath ?? second.CoverPath);
        }

        private static void RenumberPlaylist(SqliteConnection conn, SqliteTransaction tx, long playlistId)
        {
            var orderedIds = new List<long>();
            using (var listCmd = conn.CreateCommand())
            {
                listCmd.Transaction = tx;
                listCmd.CommandText = "SELECT track_id FROM playlist_tracks WHERE playlist_id = $pid ORDER BY position ASC, track_id ASC;";
                listCmd.Parameters.AddWithValue("$pid", playlistId);
                using var r = listCmd.ExecuteReader();
                while (r.Read())
                    orderedIds.Add(DbLong(r, 0));
            }

            using var renumber = conn.CreateCommand();
            renumber.Transaction = tx;
            renumber.CommandText = "UPDATE playlist_tracks SET position = $pos WHERE playlist_id = $pid AND track_id = $tid;";
            var pPos = renumber.Parameters.Add("$pos", SqliteType.Integer);
            renumber.Parameters.AddWithValue("$pid", playlistId);
            var pTid = renumber.Parameters.Add("$tid", SqliteType.Integer);
            for (var i = 0; i < orderedIds.Count; i++)
            {
                pPos.Value = i;
                pTid.Value = orderedIds[i];
                renumber.ExecuteNonQuery();
            }
        }

        private bool BackupDatabaseFile(SqliteConnection conn, string? reason = null)
        {
            var backupPath = BackupPath;
            var tempPath = backupPath + ".tmp";
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "VACUUM INTO '" + tempPath.Replace("'", "''") + "';";
                cmd.ExecuteNonQuery();
                // Never replace a good backup with a damaged or incompatible snapshot.
                if (!BackupUsable(tempPath))
                    throw new IOException("The backup snapshot failed its integrity check.");
                File.Move(tempPath, backupPath, overwrite: true);
                LastBackupError = null;
                LastBackupUtc = DateTime.UtcNow;
                return true;
            }
            catch (Exception ex)
            {
                LastBackupError = ex.Message;
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                // The backup is best-effort during normal startup; callers that perform
                // destructive work check the return value and abort when it fails.
                return false;
            }
        }

        /// <summary>Flushes committed WAL frames into the main database file so closing the app
        /// leaves no un-checkpointed sidecar behind.</summary>
        public void Checkpoint()
        {
            lock (_lock)
            {
                try
                {
                    using var conn = OpenConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cmd.ExecuteNonQuery();
                }
                catch
                {
                    // Best effort: SQLite replays the WAL on the next open anyway.
                }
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
       artwork_path, is_favorite, play_count, isrc, musicbrainz_recording_id, musicbrainz_release_id,
       loudness_rms_db, loudness_peak_db
FROM tracks
ORDER BY title COLLATE UNICASE ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(ReadTrack(reader));
                }
            }
            return result;
        }

        public Dictionary<string, (long Id, string FilePath, DateTime LastModifiedUtc, long FileSize, string? ArtworkPath)> GetExistingTrackIndex()
        {
            var map = new Dictionary<string, (long, string, DateTime, long, string?)>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id, file_path, last_modified_utc, file_size, artwork_path FROM tracks;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var id = DbLong(reader, 0);
                    var path = DbStr(reader, 1);
                    var modified = ParseUtc(DbStr(reader, 2));
                    var size = DbLong(reader, 3);
                    var art = reader.IsDBNull(4) ? null : reader.GetString(4);
                    map[path] = (id, path, modified, size, art);
                }
            }
            return map;
        }

        /// <summary>Repoints a track row (and its queue/history paths) at a new casing of the same path.</summary>
        public void UpdateTrackPathCasing(long trackId, string oldPath, string newPath)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();

                // A legacy case-duplicate twin would collide with the plain UPDATE below;
                // merge the group first (as UpsertTracks does), then recase the survivor.
                MergeCaseDuplicateTracks(conn, tx, newPath);

                long effectiveId = 0;
                using (var findId = conn.CreateCommand())
                {
                    findId.Transaction = tx;
                    findId.CommandText = "SELECT id FROM tracks WHERE id = $id LIMIT 1;";
                    findId.Parameters.AddWithValue("$id", trackId);
                    var byRowId = findId.ExecuteScalar();
                    if (byRowId != null)
                        effectiveId = Convert.ToInt64(byRowId);
                }
                if (effectiveId == 0)
                {
                    using var findByNew = conn.CreateCommand();
                    findByNew.Transaction = tx;
                    findByNew.CommandText = "SELECT id FROM tracks WHERE file_path = $path COLLATE UNICASE LIMIT 1;";
                    findByNew.Parameters.AddWithValue("$path", newPath);
                    var foundId = findByNew.ExecuteScalar();
                    if (foundId == null)
                    {
                        // Keep the duplicate merge performed above instead of rolling it back.
                        tx.Commit();
                        return;
                    }
                    effectiveId = Convert.ToInt64(foundId);
                }

                using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE tracks SET file_path = $new, folder_path = $folder WHERE id = $id;";
                    upd.Parameters.AddWithValue("$new", newPath);
                    upd.Parameters.AddWithValue("$folder", Path.GetDirectoryName(newPath) ?? string.Empty);
                    upd.Parameters.AddWithValue("$id", effectiveId);
                    upd.ExecuteNonQuery();
                }

                using (var findOverrides = conn.CreateCommand())
                {
                    findOverrides.Transaction = tx;
                    findOverrides.CommandText = "SELECT " + OverrideSelectColumns + " FROM track_overrides WHERE track_path = $old COLLATE UNICASE;";
                    findOverrides.Parameters.AddWithValue("$old", oldPath);
                    var casingOverrides = new List<(string Path, Override Values)>();
                    using (var ordr = findOverrides.ExecuteReader())
                    {
                        while (ordr.Read())
                            casingOverrides.Add((DbStr(ordr, 0), ReadOverrideRow(ordr, 1)));
                    }

                    if (casingOverrides.Count > 0)
                    {
                        // Collapse any casing variants to the single row stored under the new
                        // casing (preferring a row already at the new casing), so override
                        // lookups never depend on scan order between duplicate rows.
                        var chosen = casingOverrides.FirstOrDefault(o => string.Equals(o.Path, newPath, StringComparison.Ordinal)).Values
                                     ?? casingOverrides[0].Values;

                        using var delOverride = conn.CreateCommand();
                        delOverride.Transaction = tx;
                        delOverride.CommandText = "DELETE FROM track_overrides WHERE track_path = $old COLLATE UNICASE OR track_path = $newPath COLLATE UNICASE;";
                        delOverride.Parameters.AddWithValue("$old", oldPath);
                        delOverride.Parameters.AddWithValue("$newPath", newPath);
                        delOverride.ExecuteNonQuery();

                        using var insOverride = conn.CreateCommand();
                        insOverride.Transaction = tx;
                        InsertOverrideRow(conn, tx, newPath, chosen, replaceExisting: false);
                    }
                }

                foreach (var table in new[] { "queue_items", "play_history" })
                {
                    using var aux = conn.CreateCommand();
                    aux.Transaction = tx;
                    aux.CommandText = $"UPDATE {table} SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                    aux.Parameters.AddWithValue("$new", newPath);
                    aux.Parameters.AddWithValue("$old", oldPath);
                    aux.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public void UpsertTracks(IEnumerable<Track> tracks)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();

                // Two cheap passes instead of two SELECTs per track: on a 5k library the old
                // per-row duplicate probe and lookup dominated the whole scan.
                var existing = new Dictionary<string, (long Id, string Path)>(StringComparer.OrdinalIgnoreCase);
                using (var probe = conn.CreateCommand())
                {
                    probe.Transaction = tx;
                    probe.CommandText = "SELECT id, file_path FROM tracks;";
                    using var pr = probe.ExecuteReader();
                    while (pr.Read())
                        existing[DbStr(pr, 1)] = (DbLong(pr, 0), DbStr(pr, 1));
                }
                var caseDuplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var dup = conn.CreateCommand())
                {
                    dup.Transaction = tx;
                    dup.CommandText = "SELECT file_path FROM tracks GROUP BY file_path COLLATE UNICASE HAVING COUNT(*) > 1;";
                    using var dr = dup.ExecuteReader();
                    while (dr.Read())
                        caseDuplicates.Add(DbStr(dr, 0));
                }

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
    -- Keep an online/cache cover when a rescan finds no embedded or folder art.
    artwork_path = COALESCE(excluded.artwork_path, tracks.artwork_path),
    -- Loudness was measured from the old bytes; a changed file invalidates it.
    loudness_rms_db = CASE WHEN tracks.file_size <> excluded.file_size
                            OR tracks.last_modified_utc <> excluded.last_modified_utc
                           THEN NULL ELSE tracks.loudness_rms_db END,
    loudness_peak_db = CASE WHEN tracks.file_size <> excluded.file_size
                             OR tracks.last_modified_utc <> excluded.last_modified_utc
                            THEN NULL ELSE tracks.loudness_peak_db END,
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

                using var recase = conn.CreateCommand();
                recase.Transaction = tx;
                recase.CommandText = "UPDATE tracks SET file_path = $new_path WHERE id = $id;";
                var pRecasePath = recase.Parameters.Add("$new_path", SqliteType.Text);
                var pRecaseId = recase.Parameters.Add("$id", SqliteType.Integer);

                foreach (var t in tracks)
                {
                    if (caseDuplicates.Contains(t.FilePath))
                    {
                        MergeCaseDuplicateTracks(conn, tx, t.FilePath);
                        // The merge may have removed or repointed rows, so refresh only this key.
                        using var refresh = conn.CreateCommand();
                        refresh.Transaction = tx;
                        refresh.CommandText = "SELECT id, file_path FROM tracks WHERE file_path = $path COLLATE UNICASE;";
                        refresh.Parameters.AddWithValue("$path", t.FilePath);
                        using var rr = refresh.ExecuteReader();
                        if (rr.Read())
                            existing[t.FilePath] = (DbLong(rr, 0), DbStr(rr, 1));
                        else
                            existing.Remove(t.FilePath);
                    }

                    if (existing.TryGetValue(t.FilePath, out var found)
                        && !string.Equals(found.Path, t.FilePath, StringComparison.Ordinal))
                    {
                        pRecasePath.Value = t.FilePath;
                        pRecaseId.Value = found.Id;
                        recase.ExecuteNonQuery();

                        using var auxQueue = conn.CreateCommand();
                        auxQueue.Transaction = tx;
                        auxQueue.CommandText = "UPDATE queue_items SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                        auxQueue.Parameters.AddWithValue("$new", t.FilePath);
                        auxQueue.Parameters.AddWithValue("$old", found.Path);
                        auxQueue.ExecuteNonQuery();

                        using var auxHistory = conn.CreateCommand();
                        auxHistory.Transaction = tx;
                        auxHistory.CommandText = "UPDATE play_history SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                        auxHistory.Parameters.AddWithValue("$new", t.FilePath);
                        auxHistory.Parameters.AddWithValue("$old", found.Path);
                        auxHistory.ExecuteNonQuery();

                        existing[t.FilePath] = (found.Id, t.FilePath);
                    }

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
                cmd.CommandText = "DELETE FROM tracks WHERE file_path = $path COLLATE UNICASE;";
                var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
                using var delOverride = conn.CreateCommand();
                delOverride.Transaction = tx;
                delOverride.CommandText = "DELETE FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                var pOverridePath = delOverride.Parameters.Add("$path", SqliteType.Text);
                foreach (var p in paths)
                {
                    pPath.Value = p;
                    cmd.ExecuteNonQuery();
                    pOverridePath.Value = p;
                    delOverride.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        private static bool IsPlaceholderId(string? value)
        {
            var s = (value ?? string.Empty).Trim();
            if (s.Length == 0 || s.All(c => c == '0'))
                return true;
            return s.Equals("n/a", StringComparison.OrdinalIgnoreCase)
                || s.Equals("na", StringComparison.OrdinalIgnoreCase)
                || s.Equals("none", StringComparison.OrdinalIgnoreCase)
                || s.Equals("null", StringComparison.OrdinalIgnoreCase)
                || s.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                || s == "-";
        }

        /// <summary>A real ISRC: two-letter country code, three-character registrant, seven digits.
        /// Placeholders such as all zeros must never link two unrelated songs.</summary>
        private static bool IsValidIsrc(string? value)
        {
            var s = (value ?? string.Empty).Trim().ToUpperInvariant();
            if (s.Length != 12 || IsPlaceholderId(s))
                return false;
            if (!(s[0] >= 'A' && s[0] <= 'Z') || !(s[1] >= 'A' && s[1] <= 'Z'))
                return false;
            for (var i = 2; i < 5; i++)
                if (!char.IsAsciiLetterOrDigit(s[i]))
                    return false;
            for (var i = 5; i < 12; i++)
                if (!(s[i] >= '0' && s[i] <= '9'))
                    return false;
            return true;
        }

        /// <summary>Transfers favorites, play counts, playlist memberships and overrides from
        /// removed paths to newly added rows for the same recording, so renaming or moving a
        /// file inside the library keeps its user data. Returns old path → adopted new path.</summary>
        public Dictionary<string, string> AdoptRenamedTracks(IReadOnlyList<string> removedPaths)
        {
            var adopted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (removedPaths.Count == 0)
                return adopted;

            // A path can be reported twice when only its casing changed; adopting it twice
            // would double the transferred play count. Keep one occurrence per path and per row.
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var distinctPaths = removedPaths.Where(p => !string.IsNullOrWhiteSpace(p) && seenPaths.Add(p)).ToList();
            if (distinctPaths.Count == 0)
                return adopted;

            var removedSet = new HashSet<string>(distinctPaths, StringComparer.OrdinalIgnoreCase);
            var adoptedOldIds = new HashSet<long>();
            var adoptedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();

                using var findOld = conn.CreateCommand();
                findOld.Transaction = tx;
                findOld.CommandText = "SELECT id, is_favorite, play_count, isrc, musicbrainz_recording_id, file_size, last_modified_utc, title, artist, album, duration_seconds FROM tracks WHERE file_path = $path COLLATE UNICASE;";
                var pOldPath = findOld.Parameters.Add("$path", SqliteType.Text);

                using var findNew = conn.CreateCommand();
                findNew.Transaction = tx;
                findNew.CommandText = @"SELECT id, file_path, is_favorite, play_count, isrc, musicbrainz_recording_id FROM tracks
WHERE (TRIM(isrc) COLLATE UNICASE = $isrc AND $isrc <> '') OR (TRIM(musicbrainz_recording_id) COLLATE UNICASE = $rid AND $rid <> '');";
                var pIsrc = findNew.Parameters.Add("$isrc", SqliteType.Text);
                var pRid = findNew.Parameters.Add("$rid", SqliteType.Text);

                using var merge = conn.CreateCommand();
                merge.Transaction = tx;
                merge.CommandText = "UPDATE tracks SET is_favorite = $fav, play_count = $plays WHERE id = $id;";
                var pMergeFav = merge.Parameters.Add("$fav", SqliteType.Integer);
                var pMergePlays = merge.Parameters.Add("$plays", SqliteType.Integer);
                var pMergeId = merge.Parameters.Add("$id", SqliteType.Integer);

                using var findByFile = conn.CreateCommand();
                findByFile.Transaction = tx;
                findByFile.CommandText = @"SELECT id, file_path, is_favorite, play_count FROM tracks
WHERE file_size = $size
  AND (last_modified_utc = $mod OR ABS(julianday(last_modified_utc) - julianday($mod)) < 1.0 / 86400)
  AND title = $title COLLATE UNICASE AND artist = $artist COLLATE UNICASE AND album = $album COLLATE UNICASE
  AND ABS(duration_seconds - $dur) < 1.0;";
                var pFileSize = findByFile.Parameters.Add("$size", SqliteType.Integer);
                var pFileMod = findByFile.Parameters.Add("$mod", SqliteType.Text);
                var pFileTitle = findByFile.Parameters.Add("$title", SqliteType.Text);
                var pFileArtist = findByFile.Parameters.Add("$artist", SqliteType.Text);
                var pFileAlbum = findByFile.Parameters.Add("$album", SqliteType.Text);
                var pFileDur = findByFile.Parameters.Add("$dur", SqliteType.Real);

                using var findLoose = conn.CreateCommand();
                findLoose.Transaction = tx;
                findLoose.CommandText = @"SELECT id, file_path, title, artist, album, file_size, last_modified_utc FROM tracks
WHERE $dur > 0 AND ABS(duration_seconds - $dur) < 2.0;";
                var pLooseDur = findLoose.Parameters.Add("$dur", SqliteType.Real);

                foreach (var oldPath in distinctPaths)
                {
                    long oldId;
                    long oldSize;
                    string isrc, rid, oldMod, oldTitle, oldArtist, oldAlbum;
                    double oldDur;
                    pOldPath.Value = oldPath;
                    using (var r = findOld.ExecuteReader())
                    {
                        if (!r.Read())
                            continue;
                        oldId = DbLong(r, 0);
                        if (!adoptedOldIds.Add(oldId))
                            continue; // the same row was already adopted via a casing variant
                        isrc = DbStr(r, 3);
                        rid = DbStr(r, 4);
                        oldSize = DbLong(r, 5);
                        oldMod = DbStr(r, 6);
                        oldTitle = DbStr(r, 7);
                        oldArtist = DbStr(r, 8);
                        oldAlbum = DbStr(r, 9);
                        oldDur = DbDouble(r, 10);
                    }

                    var newId = -1L;
                    var newPath = string.Empty;

                    // First try stored recording IDs, preferring the copy in the same folder,
                    // then the same file stem and duration over an arbitrary duplicate.
                    var wantIsrcId = IsValidIsrc(isrc) ? isrc.Trim().ToUpperInvariant() : string.Empty;
                    var wantRidId = IsPlaceholderId(rid) ? string.Empty : rid.Trim();
                    if (wantIsrcId.Length > 0 || wantRidId.Length > 0)
                    {
                        pIsrc.Value = wantIsrcId;
                        pRid.Value = wantRidId;
                        var candidates = new List<(long Id, string Path, int Score)>();
                        using (var cr = findNew.ExecuteReader())
                        {
                            while (cr.Read())
                            {
                                var candidateIsrc = DbStr(cr, 4).Trim();
                                var candidateRid = DbStr(cr, 5).Trim();
                                var isrcMatch = wantIsrcId.Length > 0 && string.Equals(candidateIsrc, wantIsrcId, StringComparison.OrdinalIgnoreCase);
                                var ridMatch = wantRidId.Length > 0 && string.Equals(candidateRid, wantRidId, StringComparison.OrdinalIgnoreCase);
                                var score = (isrcMatch ? 1 : 0) + (ridMatch ? 1 : 0);
                                candidates.Add((DbLong(cr, 0), DbStr(cr, 1), score));
                            }
                        }
                        var oldFolder = Path.GetDirectoryName(oldPath) ?? string.Empty;
                        var oldStem = Path.GetFileNameWithoutExtension(oldPath);
                        foreach (var c in candidates.OrderByDescending(c => c.Score)
                                     .ThenByDescending(c => string.Equals(Path.GetDirectoryName(c.Path), oldFolder, StringComparison.OrdinalIgnoreCase) ? 2 : 0)
                                     .ThenByDescending(c => string.Equals(Path.GetFileNameWithoutExtension(c.Path), oldStem, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                                     .ThenByDescending(c => c.Id))
                        {
                            if (removedSet.Contains(c.Path) || adoptedTargets.Contains(c.Path))
                                continue;
                            newId = c.Id;
                            newPath = c.Path;
                            break;
                        }
                    }

                    // Most renames have no ISRC or MusicBrainz ID at all. A file renamed or moved
                    // in Explorer keeps its exact size, modification time and tags, so an unambiguous
                    // single match identifies the same file and preserves its user data too.
                    if (newId < 0 && oldSize > 0)
                    {
                        pFileSize.Value = oldSize;
                        pFileMod.Value = oldMod;
                        pFileTitle.Value = oldTitle;
                        pFileArtist.Value = oldArtist;
                        pFileAlbum.Value = oldAlbum;
                        pFileDur.Value = oldDur;
                        var exactMatches = new List<(long Id, string Path)>();
                        using (var fr = findByFile.ExecuteReader())
                        {
                            while (fr.Read())
                            {
                                var path = DbStr(fr, 1);
                                // Exclude the old rows themselves: a rename keeps the file's
                                // size, timestamp and tags, so the removed row matches too.
                                if (removedSet.Contains(path) || adoptedTargets.Contains(path))
                                    continue;
                                exactMatches.Add((DbLong(fr, 0), path));
                            }
                        }
                        if (exactMatches.Count == 1)
                        {
                            newId = exactMatches[0].Id;
                            newPath = exactMatches[0].Path;
                        }
                    }

                    // Renaming and retagging in one step changes tags and mtime, defeating the
                    // exact fingerprint. Score same-duration candidates by folder, stem, tags and
                    // size, and adopt only when one candidate clearly stands out.
                    if (newId < 0 && oldDur > 0)
                    {
                        pLooseDur.Value = oldDur;
                        var oldFolder = Path.GetDirectoryName(oldPath) ?? string.Empty;
                        var oldStem = Path.GetFileNameWithoutExtension(oldPath);
                        var scored = new List<(long Id, string Path, int Score, int Anchors, bool Strong)>();
                        using (var lr = findLoose.ExecuteReader())
                        {
                            while (lr.Read())
                            {
                                var id = DbLong(lr, 0);
                                var path = DbStr(lr, 1);
                                if (removedSet.Contains(path) || adoptedTargets.Contains(path))
                                    continue;
                                var candidateTitle = DbStr(lr, 2);
                                var candidateArtist = DbStr(lr, 3);
                                var candidateAlbum = DbStr(lr, 4);
                                // Empty tags must never count as a match: two untagged songs would
                                // otherwise share every "empty equals empty" field.
                                var titleMatch = oldTitle.Length > 0 && string.Equals(candidateTitle, oldTitle, StringComparison.OrdinalIgnoreCase);
                                var stemMatch = string.Equals(Path.GetFileNameWithoutExtension(path), oldStem, StringComparison.OrdinalIgnoreCase);
                                // Require an identity anchor (same title or same file stem) so two
                                // unrelated songs that happen to share size/time/tags never link.
                                if (!titleMatch && !stemMatch)
                                    continue;
                                var artistMatch = oldArtist.Length > 0 && string.Equals(candidateArtist, oldArtist, StringComparison.OrdinalIgnoreCase);
                                var albumMatch = oldAlbum.Length > 0 && string.Equals(candidateAlbum, oldAlbum, StringComparison.OrdinalIgnoreCase);
                                var folderMatch = string.Equals(Path.GetDirectoryName(path), oldFolder, StringComparison.OrdinalIgnoreCase);
                                var sizeMatch = oldSize > 0 && DbLong(lr, 5) == oldSize;
                                var modMatch = string.Equals(DbStr(lr, 6), oldMod, StringComparison.OrdinalIgnoreCase);
                                var score = 0;
                                if (folderMatch) score += 2;
                                if (stemMatch) score += 3;
                                if (titleMatch) score += 3;
                                if (artistMatch) score += 2;
                                if (albumMatch) score += 1;
                                if (sizeMatch) score += 4;
                                if (modMatch) score += 2;
                                var anchors = (folderMatch ? 1 : 0) + (stemMatch ? 1 : 0) + (titleMatch ? 1 : 0)
                                    + (artistMatch ? 1 : 0) + (albumMatch ? 1 : 0) + (sizeMatch ? 1 : 0) + (modMatch ? 1 : 0);
                                // Linking two unrelated songs merges favorites and play counts
                                // irreversibly, so only a strong, multi-signal match is adopted.
                                var strong = (titleMatch && artistMatch) || (stemMatch && (sizeMatch || modMatch || artistMatch));
                                if (strong)
                                    scored.Add((id, path, score, anchors, strong));
                            }
                        }
                        var ranked = scored.OrderByDescending(s => s.Score).ThenByDescending(s => s.Id).ToList();
                        if (ranked.Count > 0 && ranked[0].Score >= 8 && ranked[0].Anchors >= 3
                            && (ranked.Count == 1 || ranked[0].Score >= ranked[1].Score + 2))
                        {
                            newId = ranked[0].Id;
                            newPath = ranked[0].Path;
                        }
                    }
                    if (newId < 0)
                        continue;

                    adopted[oldPath] = newPath;
                    adoptedTargets.Add(newPath);
                    TransferTrackData(conn, tx, oldPath, oldId, newPath, newId);
                }

                // Delete the adopted-from rows in the SAME transaction, so a crash between
                // adoption and the caller's separate delete cannot re-adopt (and re-add
                // play counts) on the next scan.
                using (var delTracks = conn.CreateCommand())
                {
                    delTracks.Transaction = tx;
                    delTracks.CommandText = "DELETE FROM tracks WHERE file_path = $path COLLATE UNICASE;";
                    var pDelPath = delTracks.Parameters.Add("$path", SqliteType.Text);
                    using var delOverrides = conn.CreateCommand();
                    delOverrides.Transaction = tx;
                    delOverrides.CommandText = "DELETE FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                    var pDelOverridePath = delOverrides.Parameters.Add("$path", SqliteType.Text);
                    foreach (var removedPath in distinctPaths)
                    {
                        pDelPath.Value = removedPath;
                        delTracks.ExecuteNonQuery();
                        pDelOverridePath.Value = removedPath;
                        delOverrides.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                return adopted;
            }
        }

        private static void TransferTrackData(SqliteConnection conn, SqliteTransaction tx,
            string oldPath, long oldId, string newPath, long newId)
        {
            static (bool Fav, long Plays) ReadFavPlays(SqliteConnection c, SqliteTransaction t, long id)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = t;
                cmd.CommandText = "SELECT is_favorite, play_count FROM tracks WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                return r.Read() ? (DbInt(r, 0) == 1, DbLong(r, 1)) : (false, 0);
            }

            static string? ReadArt(SqliteConnection c, SqliteTransaction t, long id)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = t;
                cmd.CommandText = "SELECT artwork_path FROM tracks WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteScalar() as string;
            }

            static (double? Rms, double? Peak, long Size) ReadLoudness(SqliteConnection c, SqliteTransaction t, long id)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = t;
                cmd.CommandText = "SELECT loudness_rms_db, loudness_peak_db, file_size FROM tracks WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                using var r = cmd.ExecuteReader();
                return r.Read()
                    ? (DbNullableDouble(r, 0), DbNullableDouble(r, 1), DbLong(r, 2))
                    : (null, null, 0);
            }

            var (oldFav, oldPlays) = ReadFavPlays(conn, tx, oldId);
            var (newFav, newPlays) = ReadFavPlays(conn, tx, newId);

            // A renamed file keeps its measured loudness when the bytes are the same size;
            // a re-encoded replacement is measured again instead of inheriting stale numbers.
            var oldLoud = ReadLoudness(conn, tx, oldId);
            var newLoud = ReadLoudness(conn, tx, newId);
            if (oldLoud.Rms != null && oldLoud.Peak != null && newLoud.Rms == null
                && oldLoud.Size > 0 && oldLoud.Size == newLoud.Size)
            {
                using var loudCmd = conn.CreateCommand();
                loudCmd.Transaction = tx;
                loudCmd.CommandText = "UPDATE tracks SET loudness_rms_db = $rms, loudness_peak_db = $peak WHERE id = $id;";
                loudCmd.Parameters.AddWithValue("$rms", oldLoud.Rms.Value);
                loudCmd.Parameters.AddWithValue("$peak", oldLoud.Peak.Value);
                loudCmd.Parameters.AddWithValue("$id", newId);
                loudCmd.ExecuteNonQuery();
            }

            // An online/cached cover is user data too: keep it when the renamed file has none.
            var oldArt = ReadArt(conn, tx, oldId);
            if (oldArt != null && ReadArt(conn, tx, newId) == null)
            {
                using var artCmd = conn.CreateCommand();
                artCmd.Transaction = tx;
                artCmd.CommandText = "UPDATE tracks SET artwork_path = $art WHERE id = $id;";
                artCmd.Parameters.AddWithValue("$art", oldArt);
                artCmd.Parameters.AddWithValue("$id", newId);
                artCmd.ExecuteNonQuery();
            }

            using var merge = conn.CreateCommand();
            merge.Transaction = tx;
            merge.CommandText = "UPDATE tracks SET is_favorite = $fav, play_count = $plays WHERE id = $id;";
            var pMergeFav = merge.Parameters.Add("$fav", SqliteType.Integer);
            var pMergePlays = merge.Parameters.Add("$plays", SqliteType.Integer);
            var pMergeId = merge.Parameters.Add("$id", SqliteType.Integer);
            pMergeFav.Value = (oldFav || newFav) ? 1 : 0;
            pMergePlays.Value = oldPlays + newPlays;
            pMergeId.Value = newId;
            merge.ExecuteNonQuery();

                using (var auxQueue = conn.CreateCommand())
                {
                    auxQueue.Transaction = tx;
                    auxQueue.CommandText = "UPDATE queue_items SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                    auxQueue.Parameters.AddWithValue("$new", newPath);
                    auxQueue.Parameters.AddWithValue("$old", oldPath);
                    auxQueue.ExecuteNonQuery();
                }

                using (var auxHistory = conn.CreateCommand())
                {
                    auxHistory.Transaction = tx;
                    auxHistory.CommandText = "UPDATE play_history SET track_path = $new WHERE track_path = $old COLLATE UNICASE;";
                    auxHistory.Parameters.AddWithValue("$new", newPath);
                    auxHistory.Parameters.AddWithValue("$old", oldPath);
                    auxHistory.ExecuteNonQuery();
                }

                var affectedPlaylists = new List<long>();
                using (var listCmd = conn.CreateCommand())
                {
                    listCmd.Transaction = tx;
                    listCmd.CommandText = "SELECT playlist_id FROM playlist_tracks WHERE track_id = $tid;";
                    listCmd.Parameters.AddWithValue("$tid", oldId);
                    using var r = listCmd.ExecuteReader();
                    while (r.Read())
                        affectedPlaylists.Add(DbLong(r, 0));
                }

                using (var dedupe = conn.CreateCommand())
                {
                    dedupe.Transaction = tx;
                    dedupe.CommandText = "DELETE FROM playlist_tracks WHERE track_id = $new AND playlist_id IN (SELECT playlist_id FROM playlist_tracks WHERE track_id = $old);";
                    dedupe.Parameters.AddWithValue("$new", newId);
                    dedupe.Parameters.AddWithValue("$old", oldId);
                    dedupe.ExecuteNonQuery();
                }

                using (var repoint = conn.CreateCommand())
                {
                    repoint.Transaction = tx;
                    repoint.CommandText = "UPDATE playlist_tracks SET track_id = $new WHERE track_id = $old;";
                    repoint.Parameters.AddWithValue("$new", newId);
                    repoint.Parameters.AddWithValue("$old", oldId);
                    repoint.ExecuteNonQuery();
                }

                foreach (var playlistId in affectedPlaylists)
                    RenumberPlaylist(conn, tx, playlistId);

                Override? chosenOverride = null;
                Override? fallbackOverride = null;
                using (var findOverride = conn.CreateCommand())
                {
                    findOverride.Transaction = tx;
                    findOverride.CommandText = "SELECT " + OverrideSelectColumns + " FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                    findOverride.Parameters.AddWithValue("$path", oldPath);
                    using var r = findOverride.ExecuteReader();
                    while (r.Read())
                    {
                        var values = ReadOverrideRow(r, 1);
                        if (string.Equals(DbStr(r, 0), oldPath, StringComparison.Ordinal))
                            chosenOverride = values;
                        fallbackOverride ??= values;
                    }
                    chosenOverride ??= fallbackOverride;
                }

                if (chosenOverride != null && (chosenOverride.Title != null || chosenOverride.Artist != null || chosenOverride.Album != null
                    || chosenOverride.TrackNumber != null || chosenOverride.CoverPath != null))
                {
                    // The candidate's own override (under any casing) wins over the
                    // transferred one; INSERT OR IGNORE alone would miss casing variants.
                    bool candidateHasOverride;
                    using (var checkOverride = conn.CreateCommand())
                    {
                        checkOverride.Transaction = tx;
                        checkOverride.CommandText = "SELECT 1 FROM track_overrides WHERE track_path = $path COLLATE UNICASE LIMIT 1;";
                        checkOverride.Parameters.AddWithValue("$path", newPath);
                        candidateHasOverride = checkOverride.ExecuteScalar() != null;
                    }

                    if (!candidateHasOverride)
                        InsertOverrideRow(conn, tx, newPath, chosenOverride, replaceExisting: false);
                }
        }

        /// <summary>Deletes every track stored under a folder, and its overrides. Used when the music folder changes.
        /// When <paramref name="musicFolderSetting"/> is given, the stored music folder is switched in the same transaction.</summary>
        public int RemoveTracksUnderFolder(string folder, string? exceptFolder = null, string? musicFolderSetting = null)
        {
            static string PrefixOf(string path) => Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

            var prefix = PrefixOf(folder);
            var except = string.IsNullOrWhiteSpace(exceptFolder) ? null : PrefixOf(exceptFolder);
            lock (_lock)
            {
                using var conn = OpenConnection();
                // Snapshot the library before a purge so the removed rows can be recovered from
                // the backup if the folder change was a mistake. Abort rather than delete without one.
                if (!BackupDatabaseFile(conn, "pre-purge"))
                    throw new IOException("Could not create a safety backup before removing tracks: " + (LastBackupError ?? "unknown error"));
                using var tx = conn.BeginTransaction();
                var removed = 0;

                // Remember which queue entry is current before rows are deleted, so the
                // saved queue_index can be repointed at the same track afterwards.
                var queuePaths = new List<string>();
                var savedQueueIndex = -1;
                using (var qCmd = conn.CreateCommand())
                {
                    qCmd.Transaction = tx;
                    qCmd.CommandText = "SELECT track_path FROM queue_items ORDER BY position ASC;";
                    using var qr = qCmd.ExecuteReader();
                    while (qr.Read())
                        queuePaths.Add(DbStr(qr, 0));
                }
                using (var sCmd = conn.CreateCommand())
                {
                    sCmd.Transaction = tx;
                    sCmd.CommandText = "SELECT value FROM settings WHERE key = 'queue_index';";
                    if (sCmd.ExecuteScalar() is string rawIndex && int.TryParse(rawIndex, out var parsedIndex))
                        savedQueueIndex = parsedIndex;
                }
                var currentQueuePath = savedQueueIndex >= 0 && savedQueueIndex < queuePaths.Count ? queuePaths[savedQueueIndex] : null;

                var separator = Path.DirectorySeparatorChar;
                foreach (var (table, column) in new[] { ("tracks", "file_path"), ("track_overrides", "track_path"), ("queue_items", "track_path") })
                {
                    // Normalize both separators to the platform separator; PrefixOf uses the same one.
                    var normalized = $"replace(replace({column}, '/', $sep), '\\', $sep)";
                    using var del = conn.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = except == null
                        ? $"DELETE FROM {table} WHERE substr({normalized}, 1, length($prefix)) COLLATE UNICASE = $prefix;"
                        : $"DELETE FROM {table} WHERE substr({normalized}, 1, length($prefix)) COLLATE UNICASE = $prefix AND substr({normalized}, 1, length($except)) COLLATE UNICASE <> $except;";
                    del.Parameters.AddWithValue("$sep", separator.ToString());
                    del.Parameters.AddWithValue("$prefix", prefix);
                    if (except != null)
                        del.Parameters.AddWithValue("$except", except);
                    var count = del.ExecuteNonQuery();
                    if (table == "tracks")
                        removed = count;
                }

                if (currentQueuePath != null)
                {
                    var remainingQueuePaths = new List<string>();
                    using (var qCmd = conn.CreateCommand())
                    {
                        qCmd.Transaction = tx;
                        qCmd.CommandText = "SELECT track_path FROM queue_items ORDER BY position ASC;";
                        using var qr = qCmd.ExecuteReader();
                        while (qr.Read())
                            remainingQueuePaths.Add(DbStr(qr, 0));
                    }

                    var currentOccurrence = 0;
                    for (var i = 0; i < savedQueueIndex && i < queuePaths.Count; i++)
                    {
                        if (string.Equals(queuePaths[i], currentQueuePath, StringComparison.OrdinalIgnoreCase))
                            currentOccurrence++;
                    }

                    var newQueueIndex = -1;
                    var seenOccurrences = 0;
                    for (var i = 0; i < remainingQueuePaths.Count; i++)
                    {
                        if (!string.Equals(remainingQueuePaths[i], currentQueuePath, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (seenOccurrences == currentOccurrence)
                        {
                            newQueueIndex = i;
                            break;
                        }
                        seenOccurrences++;
                    }
                    if (newQueueIndex < 0)
                    {
                        newQueueIndex = 0;
                        UpsertSettingInTx(conn, tx, "queue_position", "0");
                    }
                    UpsertSettingInTx(conn, tx, "queue_index", newQueueIndex.ToString(CultureInfo.InvariantCulture));
                }

                if (musicFolderSetting != null)
                    UpsertSettingInTx(conn, tx, "music_folder", musicFolderSetting);

                tx.Commit();
                return removed;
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
                    insert.Parameters.AddWithValue("$track_path", entry.TrackPath ?? string.Empty);
                    insert.Parameters.AddWithValue("$title", entry.Title ?? string.Empty);
                    insert.Parameters.AddWithValue("$artist", entry.Artist ?? string.Empty);
                    insert.Parameters.AddWithValue("$album", entry.Album ?? string.Empty);
                    insert.Parameters.AddWithValue("$duration_seconds", FiniteSeconds(entry.DurationSeconds));
                    insert.Parameters.AddWithValue("$listened_seconds", FiniteSeconds(entry.ListenedSeconds));
                    insert.Parameters.AddWithValue("$played_at_utc", FormatUtc(entry.PlayedAtUtc));
                    insert.ExecuteNonQuery();
                }

                using (var update = conn.CreateCommand())
                {
                    update.Transaction = tx;
                    update.CommandText = "UPDATE tracks SET play_count = play_count + 1 WHERE file_path = $path COLLATE UNICASE;";
                    update.Parameters.AddWithValue("$path", entry.TrackPath ?? string.Empty);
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
                var conditions = new List<string>();
                if (startUtc.HasValue)
                {
                    conditions.Add("played_at_utc >= $start");
                    cmd.Parameters.AddWithValue("$start", FormatUtc(startUtc.Value));
                }
                if (endUtc.HasValue)
                {
                    conditions.Add("played_at_utc < $end");
                    cmd.Parameters.AddWithValue("$end", FormatUtc(endUtc.Value));
                }
                cmd.CommandText = @"
SELECT id, track_path, title, artist, album, duration_seconds, listened_seconds, played_at_utc
FROM play_history"
                    + (conditions.Count > 0 ? " WHERE " + string.Join(" AND ", conditions) : string.Empty)
                    + "\nORDER BY played_at_utc ASC;";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new PlayHistoryEntry
                    {
                        Id = DbLong(reader, 0),
                        TrackPath = DbStr(reader, 1),
                        Title = DbStr(reader, 2),
                        Artist = DbStr(reader, 3),
                        Album = DbStr(reader, 4),
                        DurationSeconds = DbDouble(reader, 5),
                        ListenedSeconds = DbDouble(reader, 6),
                        PlayedAtUtc = ParseUtc(DbStr(reader, 7))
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
GROUP BY track_path COLLATE UNICASE
ORDER BY last_played DESC
LIMIT $limit;";
                cmd.Parameters.AddWithValue("$limit", limit);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    paths.Add(DbStr(reader, 0));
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
                    DateTime dt;
                    try { dt = ParseUtc(DbStr(reader, 0)).ToLocalTime(); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    // Year 1970 is the fallback for an unparsable timestamp, not a real play.
                    if (dt.Year > 1970 && dt.Year <= 9998)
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
ORDER BY p.name COLLATE UNICASE ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    playlists.Add(new Playlist
                    {
                        Id = DbLong(reader, 0),
                        Name = DbStr(reader, 1),
                        CreatedUtc = ParseUtc(DbStr(reader, 2)),
                        TrackCount = (int)Math.Min(DbLong(reader, 3), int.MaxValue)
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
                var trimmedName = name?.Trim() ?? string.Empty;
                cmd.Parameters.AddWithValue("$name", trimmedName);
                cmd.Parameters.AddWithValue("$created", FormatUtc(now));
                var id = Convert.ToInt64(cmd.ExecuteScalar());
                return new Playlist { Id = id, Name = trimmedName, CreatedUtc = now, TrackCount = 0 };
            }
        }

        public void RenamePlaylist(long playlistId, string newName)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE playlists SET name = $name WHERE id = $id;";
                cmd.Parameters.AddWithValue("$name", newName?.Trim() ?? string.Empty);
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
       t.artwork_path, t.is_favorite, t.play_count, t.isrc, t.musicbrainz_recording_id, t.musicbrainz_release_id,
       t.loudness_rms_db, t.loudness_peak_db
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

        /// <summary>Adds a track to a playlist; returns false when it was already present or missing.</summary>
        public bool AddTrackToPlaylist(long playlistId, long trackId)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using (var exists = conn.CreateCommand())
                {
                    exists.CommandText = "SELECT 1 FROM tracks WHERE id = $tid;";
                    exists.Parameters.AddWithValue("$tid", trackId);
                    if (exists.ExecuteScalar() == null)
                        return false;
                }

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
                return cmd.ExecuteNonQuery() > 0;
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
                    // The same track can reach here twice if the UI reordered a duplicate row.
                    // playlist_tracks has a (playlist_id, track_id) primary key, so skip repeats.
                    var seen = new HashSet<long>();
                    var position = 0;
                    foreach (var trackId in orderedTrackIds)
                    {
                        if (!seen.Add(trackId))
                            continue;
                        pTid.Value = trackId;
                        pPos.Value = position++;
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
            if (raw.TryGetValue("music_folder", out var folder) && !string.IsNullOrWhiteSpace(folder))
                s.MusicFolder = folder;
            if (raw.TryGetValue("volume", out var vol) && double.TryParse(vol, NumberStyles.Float, CultureInfo.InvariantCulture, out var vd) && double.IsFinite(vd))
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
            if (raw.TryGetValue("normalize_volume", out var nv)) s.NormalizeVolume = nv == "1";
            if (raw.TryGetValue("normalize_mode", out var nm) && int.TryParse(nm, out var nmi) && Enum.IsDefined(typeof(LoudnessMode), nmi))
                s.NormalizeMode = (LoudnessMode)nmi;
            if (raw.TryGetValue("download_folder", out var df) && !string.IsNullOrWhiteSpace(df))
                s.DownloadFolder = df;
            if (raw.TryGetValue("watermark_blocklist", out var wb)) s.WatermarkBlocklist = wb;
            if (raw.TryGetValue("proxy_address", out var px)) s.ProxyAddress = px;
            if (raw.TryGetValue("yt_dlp_cookies_enabled", out var yc)) s.YtDlpCookiesEnabled = yc == "1";
            if (raw.TryGetValue("theme", out var th) && int.TryParse(th, out var thi) && Enum.IsDefined(typeof(AppTheme), thi))
                s.Theme = (AppTheme)thi;
            if (raw.TryGetValue("light_mode", out var lm)) s.IsLightMode = lm == "1";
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
                UpsertSettingInTx(conn, tx, "normalize_volume", s.NormalizeVolume ? "1" : "0");
                UpsertSettingInTx(conn, tx, "normalize_mode", ((int)s.NormalizeMode).ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "download_folder", s.DownloadFolder ?? string.Empty);
                UpsertSettingInTx(conn, tx, "watermark_blocklist", s.WatermarkBlocklist ?? string.Empty);
                UpsertSettingInTx(conn, tx, "proxy_address", s.ProxyAddress ?? string.Empty);
                UpsertSettingInTx(conn, tx, "yt_dlp_cookies_enabled", s.YtDlpCookiesEnabled ? "1" : "0");
                UpsertSettingInTx(conn, tx, "theme", ((int)s.Theme).ToString(CultureInfo.InvariantCulture));
                UpsertSettingInTx(conn, tx, "light_mode", s.IsLightMode ? "1" : "0");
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
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT track_path FROM queue_items ORDER BY position ASC;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        state.TrackPaths.Add(DbStr(reader, 0));
                    }
                }

                using var settingsCmd = conn.CreateCommand();
                settingsCmd.Transaction = tx;
                settingsCmd.CommandText = "SELECT key, value FROM settings WHERE key IN ('queue_index', 'queue_position', 'queue_manual');";
                using var settingsReader = settingsCmd.ExecuteReader();
                while (settingsReader.Read())
                {
                    var key = DbStr(settingsReader, 0);
                    var value = DbStr(settingsReader, 1);
                    if (key == "queue_index" && int.TryParse(value, out var iVal))
                        state.CurrentIndex = iVal;
                    else if (key == "queue_position" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dVal) && double.IsFinite(dVal))
                        state.PositionSeconds = Math.Clamp(dVal, 0, MaxSeconds);
                    else if (key == "queue_manual")
                    {
                        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
                                && idx >= 0 && idx < state.TrackPaths.Count)
                                state.ManualIndices.Add(idx);
                        }
                    }
                }
            }
            return state;
        }

        public void SaveQueueState(IReadOnlyList<string> trackPaths, int currentIndex, double positionSeconds,
            IReadOnlyList<bool>? manualFlags = null)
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
                UpsertSettingInTx(conn, tx, "queue_position", FiniteSeconds(positionSeconds).ToString("0.00", CultureInfo.InvariantCulture));
                var manual = manualFlags == null
                    ? string.Empty
                    : string.Join(",", manualFlags.Select((isManual, i) => (isManual, i))
                        .Where(x => x.isManual).Select(x => x.i.ToString(CultureInfo.InvariantCulture)));
                UpsertSettingInTx(conn, tx, "queue_manual", manual);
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
                UpsertSettingInTx(conn, tx, "queue_position", FiniteSeconds(positionSeconds).ToString("0.00", CultureInfo.InvariantCulture));
                tx.Commit();
            }
        }

        #region Metadata overrides

        private const string OverrideSelectColumns = "track_path, title, artist, album, track_number, cover_path";

        /// <summary>Null fields are untouched: raw/cleaned tags apply to them. TrackNumber uses null
        /// for untouched (0 means cleared track number). CoverPath uses null for untouched, "" for a
        /// cover explicitly removed in the library, and a file path for a library-only cover.</summary>
        public sealed record Override(string? Title, string? Artist, string? Album, int? TrackNumber = null, string? CoverPath = null);

        private static Override ReadOverrideRow(SqliteDataReader r, int start)
            => new(
                DbNullableStr(r, start),
                DbNullableStr(r, start + 1),
                DbNullableStr(r, start + 2),
                r.IsDBNull(start + 3) ? null : (int)r.GetInt64(start + 3),
                DbNullableStr(r, start + 4));

        private static void InsertOverrideRow(SqliteConnection conn, SqliteTransaction tx, string path, Override value, bool replaceExisting)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = (replaceExisting
                ? "INSERT OR REPLACE INTO track_overrides (track_path, title, artist, album, track_number, cover_path) VALUES ($path, $title, $artist, $album, $track_number, $cover_path);"
                : "INSERT INTO track_overrides (track_path, title, artist, album, track_number, cover_path) VALUES ($path, $title, $artist, $album, $track_number, $cover_path);");
            ins.Parameters.AddWithValue("$path", path);
            ins.Parameters.AddWithValue("$title", (object?)value.Title ?? DBNull.Value);
            ins.Parameters.AddWithValue("$artist", (object?)value.Artist ?? DBNull.Value);
            ins.Parameters.AddWithValue("$album", (object?)value.Album ?? DBNull.Value);
            ins.Parameters.AddWithValue("$track_number", value.TrackNumber.HasValue ? (object)value.TrackNumber.Value : DBNull.Value);
            ins.Parameters.AddWithValue("$cover_path", (object?)value.CoverPath ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }

        public Dictionary<string, Override> GetOverrides()
        {
            var dict = new Dictionary<string, Override>(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT " + OverrideSelectColumns + " FROM track_overrides;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    dict[DbStr(reader, 0)] = ReadOverrideRow(reader, 1);
            }
            return dict;
        }

        /// <summary>Saves only the non-null fields for one track; a null row removes the whole
        /// override. Null fields leave any existing override for that field intact. Pass an empty
        /// CoverPath string to mark the cover removed in the library.</summary>
        public void SaveOverride(string trackPath, Override? value)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                var path = trackPath ?? string.Empty;
                if (value == null)
                {
                    using var del = conn.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM track_overrides WHERE track_path = $path COLLATE UNICASE;";
                    del.Parameters.AddWithValue("$path", path);
                    del.ExecuteNonQuery();
                }
                else
                {
                    var title = (object?)value.Title ?? DBNull.Value;
                    var artist = (object?)value.Artist ?? DBNull.Value;
                    var album = (object?)value.Album ?? DBNull.Value;
                    var trackNumber = value.TrackNumber.HasValue ? (object)value.TrackNumber.Value : DBNull.Value;
                    var coverPath = (object?)value.CoverPath ?? DBNull.Value;
                    using (var upd = conn.CreateCommand())
                    {
                        upd.Transaction = tx;
                        upd.CommandText = @"UPDATE track_overrides
SET title = COALESCE($title, title), artist = COALESCE($artist, artist), album = COALESCE($album, album),
    track_number = COALESCE($track_number, track_number), cover_path = COALESCE($cover_path, cover_path)
WHERE track_path = $path COLLATE UNICASE;";
                        upd.Parameters.AddWithValue("$title", title);
                        upd.Parameters.AddWithValue("$artist", artist);
                        upd.Parameters.AddWithValue("$album", album);
                        upd.Parameters.AddWithValue("$track_number", trackNumber);
                        upd.Parameters.AddWithValue("$cover_path", coverPath);
                        upd.Parameters.AddWithValue("$path", path);
                        upd.ExecuteNonQuery();
                    }
                    // No existing row (or none with this exact casing) yet: insert the new fields.
                    using (var ins = conn.CreateCommand())
                    {
                        ins.Transaction = tx;
                        ins.CommandText = @"INSERT INTO track_overrides (track_path, title, artist, album, track_number, cover_path)
SELECT $path, $title, $artist, $album, $track_number, $cover_path
WHERE NOT EXISTS (SELECT 1 FROM track_overrides WHERE track_path = $path COLLATE UNICASE);";
                        ins.Parameters.AddWithValue("$path", path);
                        ins.Parameters.AddWithValue("$title", title);
                        ins.Parameters.AddWithValue("$artist", artist);
                        ins.Parameters.AddWithValue("$album", album);
                        ins.Parameters.AddWithValue("$track_number", trackNumber);
                        ins.Parameters.AddWithValue("$cover_path", coverPath);
                        ins.ExecuteNonQuery();
                    }
                }
                tx.Commit();
            }
        }

        /// <summary>Clears only the chosen override fields after those tags were written into the
        /// audio file itself, so the file's real tags (now matching the edit) drive the library.
        /// Removes the override row entirely once all fields are null.</summary>
        public void ClearOverrideFields(string trackPath, bool title, bool artist, bool album, bool trackNumber = false, bool cover = false)
        {
            if (!title && !artist && !album && !trackNumber && !cover)
                return;
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"UPDATE track_overrides
SET title = CASE WHEN $t THEN NULL ELSE title END,
    artist = CASE WHEN $a THEN NULL ELSE artist END,
    album = CASE WHEN $b THEN NULL ELSE album END,
    track_number = CASE WHEN $n THEN NULL ELSE track_number END,
    cover_path = CASE WHEN $c THEN NULL ELSE cover_path END
WHERE track_path = $path COLLATE UNICASE;";
                cmd.Parameters.AddWithValue("$t", title ? 1 : 0);
                cmd.Parameters.AddWithValue("$a", artist ? 1 : 0);
                cmd.Parameters.AddWithValue("$b", album ? 1 : 0);
                cmd.Parameters.AddWithValue("$n", trackNumber ? 1 : 0);
                cmd.Parameters.AddWithValue("$c", cover ? 1 : 0);
                cmd.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
                cmd.ExecuteNonQuery();

                using var prune = conn.CreateCommand();
                prune.Transaction = tx;
                prune.CommandText = "DELETE FROM track_overrides WHERE track_path = $path COLLATE UNICASE AND title IS NULL AND artist IS NULL AND album IS NULL AND track_number IS NULL AND cover_path IS NULL;";
                prune.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
                prune.ExecuteNonQuery();
                tx.Commit();
            }
        }

        /// <summary>Stores one track's measured loudness. Non-finite values are rejected.</summary>
        public void SaveLoudness(string trackPath, double rmsDb, double peakDb)
        {
            if (!double.IsFinite(rmsDb) || !double.IsFinite(peakDb))
                return;
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE tracks SET loudness_rms_db = $rms, loudness_peak_db = $peak WHERE file_path = $path COLLATE UNICASE;";
                cmd.Parameters.AddWithValue("$rms", rmsDb);
                cmd.Parameters.AddWithValue("$peak", peakDb);
                cmd.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
                cmd.ExecuteNonQuery();
            }
        }

        public void SetArtworkPath(string trackPath, string? artworkPath)
        {
            lock (_lock)
            {
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE tracks SET artwork_path = $art WHERE file_path = $path COLLATE UNICASE;";
                cmd.Parameters.AddWithValue("$art", (object?)artworkPath ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$path", trackPath ?? string.Empty);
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
                using var tx = conn.BeginTransaction();
                var key = "artist_image:" + (artist ?? string.Empty);

                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM settings WHERE key = $key COLLATE UNICASE;";
                    del.Parameters.AddWithValue("$key", key);
                    del.ExecuteNonQuery();
                }

                if (!string.IsNullOrEmpty(path))
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO settings (key, value) VALUES ($key, $value);";
                    ins.Parameters.AddWithValue("$key", key);
                    ins.Parameters.AddWithValue("$value", path);
                    ins.ExecuteNonQuery();
                }

                tx.Commit();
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
                    dict[DbStr(reader, 0)] = DbStr(reader, 1);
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
                return value as string ?? string.Empty;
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

        private static string DbStr(SqliteDataReader r, int i) => r.IsDBNull(i) ? string.Empty : r.GetString(i);

        /// <summary>NULL override fields mean "untouched"; never flatten them to "" when copying.</summary>
        private static string? DbNullableStr(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        private static long DbLong(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);

        private static int DbInt(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);

        private static double DbDouble(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetDouble(i);

        private static double? DbNullableDouble(SqliteDataReader r, int i)
        {
            if (r.IsDBNull(i)) return null;
            var value = r.GetDouble(i);
            return double.IsFinite(value) ? value : null;
        }

        // Merge/adoption code accumulates plays in a long; the UI model is an int, so cap at the
        // top of its range instead of overflowing when a count outgrows it.
        private static int DbPlayCount(SqliteDataReader r, int i)
        {
            var value = DbLong(r, i);
            if (value <= 0) return 0;
            return value > int.MaxValue ? int.MaxValue : (int)value;
        }

        private static Track ReadTrack(SqliteDataReader r)
        {
            return new Track
            {
                Id = DbLong(r, 0),
                FilePath = DbStr(r, 1),
                Title = DbStr(r, 2),
                Artist = DbStr(r, 3),
                Album = DbStr(r, 4),
                FolderPath = DbStr(r, 5),
                TrackNumber = DbInt(r, 6),
                DurationSeconds = DbDouble(r, 7),
                FileSize = DbLong(r, 8),
                LastModifiedUtc = ParseUtc(DbStr(r, 9)),
                DateAddedUtc = ParseUtc(DbStr(r, 10)),
                ArtworkPath = r.IsDBNull(11) ? null : r.GetString(11),
                IsFavorite = DbInt(r, 12) == 1,
                PlayCount = DbPlayCount(r, 13),
                Isrc = DbStr(r, 14),
                MusicBrainzRecordingId = DbStr(r, 15),
                MusicBrainzReleaseId = DbStr(r, 16),
                LoudnessRmsDb = DbNullableDouble(r, 17),
                LoudnessPeakDb = DbNullableDouble(r, 18)
            };
        }

        private static string FormatUtc(DateTime dt) =>
            dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        private static DateTime ParseUtc(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
                ? dt
                : DateTime.UnixEpoch;
    }
}
