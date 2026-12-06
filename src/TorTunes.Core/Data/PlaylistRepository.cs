using Dapper;
using TorTunes.Core.Models;

namespace TorTunes.Core.Data;

public sealed class Playlist
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Stable id ("pl_…") for the JM21 player; kept when renamed.</summary>
    public string Uid { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>Playlists live in the DB (SPEC §5). Items reference tracks by id, in order.</summary>
public sealed class PlaylistRepository(LibraryDb db)
{
    public event EventHandler? Changed;

    /// <summary>Tells screens to reload (playlists were changed from the library disk).</summary>
    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public IReadOnlyList<Playlist> GetAll()
    {
        using var c = db.Open();
        return c.Query<Playlist>("""
            SELECT p.id, p.name, p.uid, (SELECT COUNT(*) FROM playlist_items i WHERE i.playlist_id = p.id) AS count
            FROM playlists p WHERE p.deleted = 0 ORDER BY p.name COLLATE NOCASE
            """).AsList();
    }

    public Playlist? Get(long id) => GetAll().FirstOrDefault(p => p.Id == id);

    public IReadOnlyList<long> GetTrackIds(long playlistId)
    {
        using var c = db.Open();
        return c.Query<long>("SELECT track_id FROM playlist_items WHERE playlist_id = @playlistId ORDER BY position", new { playlistId }).AsList();
    }

    /// <summary>Tracks in playlist order, resolved against <paramref name="byId"/>. Missing tracks are skipped.</summary>
    public IReadOnlyList<Track> GetTracks(long playlistId, IReadOnlyDictionary<long, Track> byId) =>
        GetTrackIds(playlistId).Where(byId.ContainsKey).Select(id => byId[id]).ToList();

    public Playlist Create(string name, IEnumerable<long>? trackIds = null)
    {
        using var c = db.Open();
        var id = c.ExecuteScalar<long>("INSERT INTO playlists(name, uid, changed_ticks) VALUES (@name, @uid, @now) RETURNING id", new { now = Now(), name = UniqueName(c, name), uid = GroupIds.NewId("pl_") });
        if (trackIds != null) SetItems(c, id, trackIds.ToList());
        Changed?.Invoke(this, EventArgs.Empty);
        return Get(id)!;
    }

    public void Rename(long id, string name)
    {
        using var c = db.Open();
        c.Execute("UPDATE playlists SET name = @name, changed_ticks = @now WHERE id = @id", new { id, name = name.Trim(), now = Now() });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        // Kept as a marker so the deletion reaches the library disk and the other computer.
        using (var tx = c.BeginTransaction())
        {
            c.Execute("DELETE FROM playlist_items WHERE playlist_id = @id", new { id }, tx);
            c.Execute("UPDATE playlists SET deleted = 1, uids_json = NULL, changed_ticks = @now WHERE id = @id", new { id, now = Now() }, tx);
            tx.Commit();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetItems(long id, IReadOnlyList<long> trackIds)
    {
        using var c = db.Open();
        SetItems(c, id, trackIds);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void AddTracks(long id, IEnumerable<long> trackIds)
    {
        var all = GetTrackIds(id).Concat(trackIds).ToList();
        SetItems(id, all);
    }

    private static void SetItems(Microsoft.Data.Sqlite.SqliteConnection c, long id, IReadOnlyList<long> trackIds)
    {
        using var tx = c.BeginTransaction();
        c.Execute("DELETE FROM playlist_items WHERE playlist_id = @id", new { id }, tx);
        c.Execute("UPDATE playlists SET changed_ticks = @now, uids_json = NULL WHERE id = @id", new { id, now = Now() }, tx);
        for (int i = 0; i < trackIds.Count; i++)
            c.Execute("INSERT INTO playlist_items(playlist_id, position, track_id) VALUES (@id, @i, @t)", new { id, i, t = trackIds[i] }, tx);
        tx.Commit();
    }

    private static long Now() => DateTime.UtcNow.Ticks - DateTime.UtcNow.Ticks % TimeSpan.TicksPerMillisecond;

    private static string UniqueName(Microsoft.Data.Sqlite.SqliteConnection c, string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Untitled Playlist" : name.Trim();
        var existing = c.Query<string>("SELECT name FROM playlists WHERE deleted = 0").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(name)) return name;
        for (int n = 2; ; n++)
            if (!existing.Contains($"{name} {n}")) return $"{name} {n}";
    }
}
