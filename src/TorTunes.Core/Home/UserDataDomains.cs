using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using TorTunes.Core.Data;

namespace TorTunes.Core.Home;

/// <summary>favorites.json on the library disk: hearts by song, album and artist id. Un-hearts are kept so they travel.</summary>
public sealed class FavoritesDomain(FavoritesRepository favorites) : IHomeDomain
{
    public string FileName => "favorites.json";

    public IReadOnlyList<HomeItem> Export() =>
        favorites.GetAll().Select(f => new HomeItem($"{f.Type}|{f.Uid}", f.ChangedTicks, !f.Favorite, "{}")).ToList();

    public void Import(IReadOnlyList<HomeItem> newer) =>
        favorites.MergeFrom(newer.Select(i =>
        {
            var at = i.Key.IndexOf('|');
            return at < 0 ? null : new FavoriteItem(i.Key[..at], i.Key[(at + 1)..], !i.Deleted, i.ChangedTicks);
        }).OfType<FavoriteItem>());
}

/// <summary>
/// playlists.json: every playlist by its id, with its songs as song ids (never local numbers). A deleted playlist stays
/// as a marker. Songs the disk lists that this computer hasn't scanned yet are kept aside and put in once they appear.
/// </summary>
public sealed class PlaylistsDomain(LibraryDb db) : IHomeDomain
{
    public string FileName => "playlists.json";

    private sealed record Row(long Id, string Uid, string Name, long ChangedTicks, long Deleted, string? UidsJson);

    public IReadOnlyList<HomeItem> Export()
    {
        using var c = db.Open();
        Reconcile(c);
        var items = new List<HomeItem>();
        foreach (var p in c.Query<Row>("SELECT id AS Id, uid AS Uid, name AS Name, changed_ticks AS ChangedTicks, deleted AS Deleted, uids_json AS UidsJson FROM playlists WHERE uid <> ''"))
        {
            var uids = p.Deleted != 0 ? [] : p.UidsJson != null ? JsonSerializer.Deserialize<List<string>>(p.UidsJson)! :
                c.Query<string>("SELECT t.uid FROM playlist_items i JOIN tracks t ON t.id = i.track_id WHERE i.playlist_id = @Id ORDER BY i.position", new { p.Id }).AsList();
            var v = new JsonObject { ["name"] = p.Name, ["songs"] = new JsonArray(uids.Select(u => (JsonNode)u).ToArray()) };
            items.Add(new HomeItem("pl|" + p.Uid, p.ChangedTicks, p.Deleted != 0, v.ToJsonString()));
        }
        return items;
    }

    public void Import(IReadOnlyList<HomeItem> newer)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var i in newer)
        {
            if (!i.Key.StartsWith("pl|")) continue;
            var uid = i.Key[3..];
            var id = c.ExecuteScalar<long?>("SELECT id FROM playlists WHERE uid = @uid", new { uid }, tx);
            if (i.Deleted)
            {
                if (id == null) c.Execute("INSERT INTO playlists(name, uid, changed_ticks, deleted) VALUES ('', @uid, @t, 1)", new { uid, t = i.ChangedTicks }, tx);
                else
                {
                    c.Execute("DELETE FROM playlist_items WHERE playlist_id = @id", new { id }, tx);
                    c.Execute("UPDATE playlists SET deleted = 1, uids_json = NULL, changed_ticks = @t WHERE id = @id", new { id, t = i.ChangedTicks }, tx);
                }
                continue;
            }
            JsonObject v;
            try { v = JsonNode.Parse(i.ValueJson)!.AsObject(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
            var name = v["name"]?.GetValue<string>() ?? "Untitled Playlist";
            var songs = (v["songs"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList() ?? [];
            id ??= c.ExecuteScalar<long>("INSERT INTO playlists(name, uid, changed_ticks) VALUES (@name, @uid, @t) RETURNING id", new { name, uid, t = i.ChangedTicks }, tx);
            c.Execute("UPDATE playlists SET name = @name, deleted = 0, changed_ticks = @t WHERE id = @id", new { id, name, t = i.ChangedTicks }, tx);
            SetSongs(c, tx, id.Value, songs);
        }
        tx.Commit();
    }

    /// <summary>Puts the songs in; if some aren't in this library yet, the full list is remembered to retry.</summary>
    private static void SetSongs(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, long id, List<string> uids)
    {
        var known = c.Query<(string Uid, long Id)>("SELECT uid, id FROM tracks WHERE uid IN @uids", new { uids }, tx).ToDictionary(r => r.Uid, r => r.Id);
        c.Execute("DELETE FROM playlist_items WHERE playlist_id = @id", new { id }, tx);
        int pos = 0;
        foreach (var u in uids.Where(known.ContainsKey))
            c.Execute("INSERT INTO playlist_items(playlist_id, position, track_id) VALUES (@id, @pos, @t)", new { id, pos = pos++, t = known[u] }, tx);
        var complete = uids.All(known.ContainsKey);
        c.Execute("UPDATE playlists SET uids_json = @json WHERE id = @id", new { id, json = complete ? null : JsonSerializer.Serialize(uids) }, tx);
    }

    /// <summary>Playlists waiting for songs that weren't scanned yet get them now, if they've appeared.</summary>
    private static void Reconcile(Microsoft.Data.Sqlite.SqliteConnection c)
    {
        var waiting = c.Query<(long Id, string Json)>("SELECT id, uids_json FROM playlists WHERE uids_json IS NOT NULL AND deleted = 0").AsList();
        if (waiting.Count == 0) return;
        using var tx = c.BeginTransaction();
        foreach (var (id, json) in waiting) SetSongs(c, tx, id, JsonSerializer.Deserialize<List<string>>(json)!);
        tx.Commit();
    }
}
