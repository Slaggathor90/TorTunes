using Dapper;
using Microsoft.Data.Sqlite;
using TorTunes.Core.Models;

namespace TorTunes.Core.Data;

public sealed class TrackRepository(LibraryDb db)
{
    private const string Columns = """
        id, root_id, path, rel_path, mtime_ticks, size, duration_ms, codec, bit_depth, sample_rate, bitrate,
        title, artist, album_artist, album, year, genre, track_no, track_total, disc_no, disc_total,
        composer, comment, audio_hash, tag_hash, has_cover, cover_hash, added_ticks, uid, album_uid, artist_uid
        """;

    public IReadOnlyList<Track> GetAll()
    {
        using var c = db.Open();
        return c.Query<Track>($"SELECT {Columns} FROM tracks").AsList();
    }

    public IReadOnlyList<Track> GetByRoot(long rootId)
    {
        using var c = db.Open();
        return c.Query<Track>($"SELECT {Columns} FROM tracks WHERE root_id = @rootId", new { rootId }).AsList();
    }

    public Track? GetById(long id)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<Track>($"SELECT {Columns} FROM tracks WHERE id = @id", new { id });
    }

    public Track? GetByPath(string path)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<Track>($"SELECT {Columns} FROM tracks WHERE path_key = @key", new { key = PathUtil.Key(path) });
    }

    public IReadOnlyList<Track> GetByIds(IEnumerable<long> ids)
    {
        using var c = db.Open();
        return c.Query<Track>($"SELECT {Columns} FROM tracks WHERE id IN @ids", new { ids = ids.ToArray() }).AsList();
    }

    public int Count()
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM tracks");
    }

    /// <summary>
    /// Inserts or updates by normalized path. Never creates a second row for the same file.
    /// Sets <see cref="Track.Id"/> on the passed objects.
    /// </summary>
    public void Upsert(IEnumerable<Track> tracks)
    {
        var list = tracks as IReadOnlyCollection<Track> ?? tracks.ToList();
        if (list.Count == 0) return;
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var t in list)
            (t.Id, t.AddedTicks, t.Uid) = UpsertOne(c, tx, t);
        GroupIds.Assign(c, tx, list, db.Hints);
        tx.Commit();
    }

    /// <summary>
    /// Inserts or updates by path. A new song gets <see cref="Track.Uid"/> if set (carried over from a moved file),
    /// else a new one; an existing song always keeps its uid.
    /// </summary>
    private static (long Id, long AddedTicks, string Uid) UpsertOne(SqliteConnection c, SqliteTransaction tx, Track t)
    {
        t.Path = PathUtil.Normalize(t.Path);
        return c.QuerySingle<(long, long, string)>("""
            INSERT INTO tracks (root_id, path, path_key, rel_path, mtime_ticks, size, duration_ms, codec, bit_depth,
                sample_rate, bitrate, title, artist, album_artist, album, year, genre, track_no, track_total, disc_no,
                disc_total, composer, comment, audio_hash, tag_hash, has_cover, cover_hash, added_ticks, uid)
            VALUES (@RootId, @Path, @PathKey, @RelPath, @MtimeTicks, @Size, @DurationMs, @Codec, @BitDepth,
                @SampleRate, @Bitrate, @Title, @Artist, @AlbumArtist, @Album, @Year, @Genre, @TrackNo, @TrackTotal, @DiscNo,
                @DiscTotal, @Composer, @Comment, @AudioHash, @TagHash, @HasCover, @CoverHash, @AddedTicks, @Uid)
            ON CONFLICT(path_key) DO UPDATE SET
                root_id = excluded.root_id, path = excluded.path, rel_path = excluded.rel_path,
                mtime_ticks = excluded.mtime_ticks, size = excluded.size, duration_ms = excluded.duration_ms,
                codec = excluded.codec, bit_depth = excluded.bit_depth, sample_rate = excluded.sample_rate,
                bitrate = excluded.bitrate, title = excluded.title, artist = excluded.artist,
                album_artist = excluded.album_artist, album = excluded.album, year = excluded.year,
                genre = excluded.genre, track_no = excluded.track_no, track_total = excluded.track_total,
                disc_no = excluded.disc_no, disc_total = excluded.disc_total, composer = excluded.composer,
                comment = excluded.comment, audio_hash = excluded.audio_hash, tag_hash = excluded.tag_hash,
                has_cover = excluded.has_cover, cover_hash = excluded.cover_hash,
                added_ticks = CASE WHEN tracks.added_ticks = 0 THEN excluded.added_ticks ELSE tracks.added_ticks END
            RETURNING id, added_ticks, uid
            """, new
        {
            t.RootId, t.Path, PathKey = PathUtil.Key(t.Path), t.RelPath, t.MtimeTicks, t.Size, t.DurationMs,
            Codec = (int)t.Codec, t.BitDepth, t.SampleRate, t.Bitrate, t.Title, t.Artist, t.AlbumArtist, t.Album,
            t.Year, t.Genre, t.TrackNo, t.TrackTotal, t.DiscNo, t.DiscTotal, t.Composer, t.Comment, t.AudioHash,
            t.TagHash, t.HasCover, t.CoverHash,
            AddedTicks = t.AddedTicks > 0 ? t.AddedTicks : LibraryDb.CreatedTicks(t.Path) ?? DateTime.UtcNow.Ticks,
            Uid = t.Uid.Length > 0 ? t.Uid : GroupIds.NewId("t_"),
        }, tx);
    }

    /// <summary>Tracks whose path is the given folder or inside it.</summary>
    public IReadOnlyList<Track> GetUnderFolder(string folder)
    {
        var key = PathUtil.Key(folder);
        using var c = db.Open();
        return c.Query<Track>($"SELECT {Columns} FROM tracks WHERE path_key = @key OR substr(path_key, 1, length(@prefix)) = @prefix",
            new { key, prefix = PathUtil.FolderPrefix(key) }).AsList();
    }

    public void DeleteByPaths(IEnumerable<string> paths)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var p in paths)
        {
            var key = PathUtil.Key(p);
            TouchPlaylistsOf(c, tx, "path_key = @key", new { key });
            c.Execute("DELETE FROM tracks WHERE path_key = @key", new { key }, tx);
        }
        tx.Commit();
    }

    /// <summary>Removes every track whose path is the given folder or inside it.</summary>
    public int DeleteUnderFolder(string folder)
    {
        var key = PathUtil.Key(folder);
        using var c = db.Open();
        var args = new { key, prefix = PathUtil.FolderPrefix(key) };
        TouchPlaylistsOf(c, null, "path_key = @key OR substr(path_key, 1, length(@prefix)) = @prefix", args);
        return c.Execute("DELETE FROM tracks WHERE path_key = @key OR substr(path_key, 1, length(@prefix)) = @prefix", args);
    }

    /// <summary>Playlists that lose a song because it is deleted count as changed (so the library disk learns of it).</summary>
    private static void TouchPlaylistsOf(SqliteConnection c, SqliteTransaction? tx, string trackWhere, object args)
    {
        var now = DateTime.UtcNow.Ticks - DateTime.UtcNow.Ticks % TimeSpan.TicksPerMillisecond;
        var p = new DynamicParameters(args);
        p.Add("now", now);
        c.Execute($"UPDATE playlists SET changed_ticks = @now WHERE id IN (SELECT playlist_id FROM playlist_items WHERE track_id IN (SELECT id FROM tracks WHERE {trackWhere}))", p, tx);
    }
}
