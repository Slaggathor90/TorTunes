using Dapper;
using Microsoft.Data.Sqlite;

namespace TorTunes.Core.Data;

/// <summary>Owns the SQLite file and its schema. Open short-lived connections via <see cref="Open"/>.</summary>
public sealed class LibraryDb
{
    private const int SchemaVersion = 12;

    public string FilePath { get; }

    /// <summary>Ids read from the library disk, offered to the scanner before it makes up new ones.</summary>
    public Home.IdHints Hints { get; } = new();
    private readonly string _connectionString;

    static LibraryDb()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public LibraryDb(string filePath)
    {
        FilePath = filePath;
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
        }.ToString();
        Migrate();
    }

    /// <summary>Default location: %LOCALAPPDATA%\TorTunes\library.db, overridable with the TORTUNES_DB environment variable (for testing).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("TORTUNES_DB") is { Length: > 0 } overridePath
            ? overridePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorTunes", "library.db");

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        c.Execute("PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        c.Execute("PRAGMA journal_mode = WAL;");
        var version = c.ExecuteScalar<long>("PRAGMA user_version;");
        if (version < 1)
        {
            using var tx = c.BeginTransaction();
            c.Execute("""
                CREATE TABLE IF NOT EXISTS roots (
                    id        INTEGER PRIMARY KEY,
                    path      TEXT NOT NULL,
                    path_key  TEXT NOT NULL UNIQUE
                );
                CREATE TABLE IF NOT EXISTS tracks (
                    id           INTEGER PRIMARY KEY,
                    root_id      INTEGER NOT NULL REFERENCES roots(id) ON DELETE CASCADE,
                    path         TEXT NOT NULL,
                    path_key     TEXT NOT NULL UNIQUE,
                    rel_path     TEXT NOT NULL,
                    mtime_ticks  INTEGER NOT NULL,
                    size         INTEGER NOT NULL,
                    duration_ms  INTEGER NOT NULL DEFAULT 0,
                    codec        INTEGER NOT NULL DEFAULT 0,
                    bit_depth    INTEGER NOT NULL DEFAULT 0,
                    sample_rate  INTEGER NOT NULL DEFAULT 0,
                    bitrate      INTEGER NOT NULL DEFAULT 0,
                    title        TEXT NOT NULL DEFAULT '',
                    artist       TEXT NOT NULL DEFAULT '',
                    album_artist TEXT NOT NULL DEFAULT '',
                    album        TEXT NOT NULL DEFAULT '',
                    year         INTEGER NOT NULL DEFAULT 0,
                    genre        TEXT NOT NULL DEFAULT '',
                    track_no     INTEGER NOT NULL DEFAULT 0,
                    track_total  INTEGER NOT NULL DEFAULT 0,
                    disc_no      INTEGER NOT NULL DEFAULT 0,
                    disc_total   INTEGER NOT NULL DEFAULT 0,
                    composer     TEXT NOT NULL DEFAULT '',
                    comment      TEXT NOT NULL DEFAULT '',
                    audio_hash   TEXT NOT NULL DEFAULT '',
                    tag_hash     TEXT NOT NULL DEFAULT '',
                    has_cover    INTEGER NOT NULL DEFAULT 0,
                    cover_hash   TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS ix_tracks_root  ON tracks(root_id);
                CREATE INDEX IF NOT EXISTS ix_tracks_album ON tracks(album_artist, album);

                CREATE TABLE IF NOT EXISTS playlists (
                    id    INTEGER PRIMARY KEY,
                    name  TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS playlist_items (
                    playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                    position    INTEGER NOT NULL,
                    track_id    INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                    PRIMARY KEY (playlist_id, position)
                );

                CREATE TABLE IF NOT EXISTS settings (
                    key   TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """, transaction: tx);
            c.Execute("PRAGMA user_version = 1;", transaction: tx);
            tx.Commit();
            version = 1;
        }
        if (version < 2)
        {
            // Date added. Songs already in the library get their file's creation time (on Windows that's when the file
            // was copied there), or its modified time if the file can't be found.
            using var tx = c.BeginTransaction();
            c.Execute("ALTER TABLE tracks ADD COLUMN added_ticks INTEGER NOT NULL DEFAULT 0;", transaction: tx);
            var rows = c.Query<(long Id, string Path, long MtimeTicks)>("SELECT id, path, mtime_ticks FROM tracks", transaction: tx).AsList();
            foreach (var (id, path, mtime) in rows)
                c.Execute("UPDATE tracks SET added_ticks = @ticks WHERE id = @id", new { id, ticks = CreatedTicks(path) ?? mtime }, tx);
            c.Execute("PRAGMA user_version = 2;", transaction: tx);
            tx.Commit();
        }
        if (version < 3)
        {
            // Library folders remember their disk, so they're found again if the drive letter changes. Filled in for
            // existing folders the next time their disk is connected (see RootRepository.Relocate).
            using var tx = c.BeginTransaction();
            c.Execute("""
                ALTER TABLE roots ADD COLUMN volume_id   TEXT NOT NULL DEFAULT '';
                ALTER TABLE roots ADD COLUMN volume_path TEXT NOT NULL DEFAULT '';
                """, transaction: tx);
            c.Execute("PRAGMA user_version = 3;", transaction: tx);
            tx.Commit();
        }
        if (version < 4)
        {
            // Path keys now ignore how accented letters are stored (see PathUtil.Key): recompute the saved ones.
            using var tx = c.BeginTransaction();
            foreach (var table in new[] { "roots", "tracks" })
            {
                var rows = c.Query<(long Id, string Path, string PathKey)>($"SELECT id, path, path_key FROM {table}", transaction: tx).AsList();
                foreach (var (id, path, oldKey) in rows)
                {
                    var key = PathUtil.Key(path);
                    if (key != oldKey) c.Execute($"UPDATE OR IGNORE {table} SET path_key = @key WHERE id = @id", new { key, id }, tx);
                }
            }
            c.Execute("PRAGMA user_version = 4;", transaction: tx);
            tx.Commit();
        }
        if (version < 5)
        {
            // Play history, for Recently Played and Most Played. A song's plays go when the song leaves the library.
            using var tx = c.BeginTransaction();
            c.Execute("""
                CREATE TABLE IF NOT EXISTS plays (
                    id            INTEGER PRIMARY KEY,
                    track_id      INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                    played_ticks  INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_plays_track  ON plays(track_id);
                CREATE INDEX IF NOT EXISTS ix_plays_played ON plays(played_ticks);
                """, transaction: tx);
            c.Execute("PRAGMA user_version = 5;", transaction: tx);
            tx.Commit();
        }
        if (version < 6)
        {
            // Every start of a song is now a row (for Recently Played); "counted" marks the ones listened to long
            // enough for Most Played. Rows from before were only written for full listens, so they count.
            using var tx = c.BeginTransaction();
            var hasColumn = c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('plays') WHERE name = 'counted'", transaction: tx) > 0;
            if (!hasColumn) c.Execute("ALTER TABLE plays ADD COLUMN counted INTEGER NOT NULL DEFAULT 1;", transaction: tx);
            c.Execute("PRAGMA user_version = 6;", transaction: tx);
            tx.Commit();
        }
        if (version < 7)
        {
            // Songs deleted from the library while their files were kept: scans skip these paths.
            using var tx = c.BeginTransaction();
            c.Execute("""
                CREATE TABLE IF NOT EXISTS removed_paths (
                    path_key       TEXT PRIMARY KEY,
                    path           TEXT NOT NULL,
                    removed_ticks  INTEGER NOT NULL
                );
                """, transaction: tx);
            c.Execute("PRAGMA user_version = 7;", transaction: tx);
            tx.Commit();
        }
        if (version < 8)
        {
            // Stable ids for the JM21 player (SYNC-FORMAT.md): tracks, albums, artists and playlists. Existing songs and
            // playlists get theirs now; albums and artists are created from the songs' current tags.
            using var tx = c.BeginTransaction();
            void AddColumn(string table, string column)
            {
                if (c.ExecuteScalar<long>($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column", new { column }, tx) == 0)
                    c.Execute($"ALTER TABLE {table} ADD COLUMN {column} TEXT NOT NULL DEFAULT '';", transaction: tx);
            }
            AddColumn("tracks", "uid");
            AddColumn("tracks", "album_uid");
            AddColumn("tracks", "artist_uid");
            AddColumn("playlists", "uid");
            c.Execute("""
                CREATE TABLE IF NOT EXISTS albums  (uid TEXT PRIMARY KEY, key TEXT NOT NULL UNIQUE);
                CREATE TABLE IF NOT EXISTS artists (uid TEXT PRIMARY KEY, key TEXT NOT NULL UNIQUE);
                """, transaction: tx);
            foreach (var id in c.Query<long>("SELECT id FROM tracks WHERE uid = ''", transaction: tx).AsList())
                c.Execute("UPDATE tracks SET uid = @uid WHERE id = @id", new { id, uid = GroupIds.NewId("t_") }, tx);
            foreach (var id in c.Query<long>("SELECT id FROM playlists WHERE uid = ''", transaction: tx).AsList())
                c.Execute("UPDATE playlists SET uid = @uid WHERE id = @id", new { id, uid = GroupIds.NewId("pl_") }, tx);
            var tracks = c.Query<Models.Track>("SELECT id, artist, album_artist, album FROM tracks", transaction: tx).AsList();
            GroupIds.Assign(c, tx, tracks);
            c.Execute("CREATE UNIQUE INDEX IF NOT EXISTS ix_tracks_uid ON tracks(uid);", transaction: tx);
            c.Execute("PRAGMA user_version = 8;", transaction: tx);
            tx.Commit();
        }
        if (version < 9)
        {
            // Favorites (database only, never tags), by stable id. Un-favorites stay as favorite = 0 so removals sync.
            using var tx = c.BeginTransaction();
            c.Execute("""
                CREATE TABLE IF NOT EXISTS favorites (
                    type           TEXT NOT NULL,
                    uid            TEXT NOT NULL,
                    favorite       INTEGER NOT NULL,
                    changed_ticks  INTEGER NOT NULL,
                    PRIMARY KEY (type, uid)
                );
                """, transaction: tx);
            c.Execute("PRAGMA user_version = 9;", transaction: tx);
            tx.Commit();
        }
        if (version < 10)
        {
            // Waveforms for the JM21 player, by audio hash (tag edits never recalculate them).
            using var tx = c.BeginTransaction();
            c.Execute("CREATE TABLE IF NOT EXISTS waveforms (audio_hash TEXT PRIMARY KEY, data BLOB NOT NULL);", transaction: tx);
            c.Execute("PRAGMA user_version = 10;", transaction: tx);
            tx.Commit();
        }
        if (version < 11)
        {
            // Playlists travel with the library disk: each has a change time, and a deleted one stays as a marker
            // (deleted = 1) so the deletion reaches the other computer. uids_json holds the full song list of a
            // playlist taken from the disk while some of its songs weren't in this library yet.
            using var tx = c.BeginTransaction();
            void AddColumn(string column, string definition)
            {
                if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('playlists') WHERE name = @column", new { column }, tx) == 0)
                    c.Execute($"ALTER TABLE playlists ADD COLUMN {column} {definition};", transaction: tx);
            }
            AddColumn("changed_ticks", "INTEGER NOT NULL DEFAULT 0");
            AddColumn("deleted", "INTEGER NOT NULL DEFAULT 0");
            AddColumn("uids_json", "TEXT");
            c.Execute("UPDATE playlists SET changed_ticks = @now WHERE changed_ticks = 0", new { now = DateTime.UtcNow.Ticks }, tx);
            c.Execute("PRAGMA user_version = 11;", transaction: tx);
            tx.Commit();
        }
        if (version < 12)
        {
            // Songs kept out of the library also travel with the disk: a restored one stays as a marker (deleted = 1).
            using var tx = c.BeginTransaction();
            if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('removed_paths') WHERE name = 'deleted'", transaction: tx) == 0)
                c.Execute("ALTER TABLE removed_paths ADD COLUMN deleted INTEGER NOT NULL DEFAULT 0;", transaction: tx);
            c.Execute($"PRAGMA user_version = {SchemaVersion};", transaction: tx);
            tx.Commit();
        }
    }

    /// <summary>The file's creation time in UTC ticks, or null if it can't be read.</summary>
    public static long? CreatedTicks(string path)
    {
        try { return File.Exists(path) ? File.GetCreationTimeUtc(path).Ticks : null; }
        catch (Exception) { return null; }
    }

    public string? GetSetting(string key)
    {
        using var c = Open();
        return c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = @key", new { key });
    }

    public void SetSetting(string key, string value)
    {
        using var c = Open();
        c.Execute("INSERT INTO settings(key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            new { key, value });
    }
}
