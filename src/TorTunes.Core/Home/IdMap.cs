using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.Core.Home;

/// <summary>Machine-independent names for things on the library disk: root-relative, forward slashes, Unicode NFC, case-folded.</summary>
public static class HomeKeys
{
    /// <summary>A song's key: its folder's path inside the disk plus its path inside that folder.</summary>
    public static string Track(string rootVolumePath, string relPath)
    {
        var s = (rootVolumePath.Trim('\\', '/') + "/" + relPath).Replace('\\', '/').Trim('/');
        while (s.Contains("//")) s = s.Replace("//", "/");
        return "t|" + s.Normalize(NormalizationForm.FormC).ToUpperInvariant();
    }

    public static string Album(string key) => "al|" + key;
    public static string Artist(string key) => "ar|" + key;
}

/// <summary>
/// Ids found on the library disk, offered to the scanner before it makes up new ones, so every computer
/// gives the same song, album and artist the same id (favorites and playlists depend on it).
/// </summary>
public sealed class IdHints
{
    private volatile Snapshot _s = new([], [], [], []);

    private sealed record Snapshot(Dictionary<string, (string Uid, long Added)> ByTrack, Dictionary<string, (string Uid, long Added)> ByHash,
        Dictionary<string, string> Albums, Dictionary<string, string> Artists);

    public void Load(IEnumerable<HomeItem> items)
    {
        var byTrack = new Dictionary<string, (string, long)>(); var byHash = new Dictionary<string, (string, long)>();
        var albums = new Dictionary<string, string>(); var artists = new Dictionary<string, string>();
        foreach (var i in items.Where(i => !i.Deleted))
        {
            try
            {
                var v = JsonNode.Parse(i.ValueJson)!.AsObject();
                var uid = v["uid"]!.GetValue<string>();
                if (i.Key.StartsWith("t|"))
                {
                    var added = v["added"]?.GetValue<long>() ?? 0;
                    byTrack[i.Key] = (uid, added);
                    if (v["hash"]?.GetValue<string>() is { Length: > 0 } h) byHash[h] = (uid, added);
                }
                else if (i.Key.StartsWith("al|")) albums[i.Key[3..]] = uid;
                else if (i.Key.StartsWith("ar|")) artists[i.Key[3..]] = uid;
            }
            catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException) { }
        }
        _s = new Snapshot(byTrack, byHash, albums, artists);
    }

    /// <summary>The id the disk has for this song (by path, else by identical audio), or null.</summary>
    public (string Uid, long Added)? ForTrack(string rootVolumePath, string relPath, string audioHash)
    {
        var s = _s;
        if (s.ByTrack.TryGetValue(HomeKeys.Track(rootVolumePath, relPath), out var a)) return a;
        if (audioHash.Length > 0 && s.ByHash.TryGetValue(audioHash, out var b)) return b;
        return null;
    }

    public string? ForAlbum(string key) => _s.Albums.GetValueOrDefault(key);
    public string? ForArtist(string key) => _s.Artists.GetValueOrDefault(key);
}

/// <summary>
/// ids.json: every song's id (by root-relative path, with its audio hash as a fallback) and every album and artist id.
/// Importing never changes local rows except to adopt the disk's id for something this computer named differently.
/// </summary>
public sealed class IdMapDomain(LibraryDb db, IReadOnlyList<LibraryRoot> roots) : IHomeDomain
{
    public string FileName => "ids.json";
    public bool DiskWinsTies => true;

    /// <summary>Reads the ids on the disk into <see cref="LibraryDb.Hints"/>. Do this before scanning.</summary>
    public static void LoadHints(LibraryDb db, IEnumerable<LibraryRoot> roots)
    {
        var all = new List<HomeItem>();
        foreach (var r in roots)
        {
            var read = HomeFile.Read(Path.Combine(HomeFile.FolderOf(r.Path), "ids.json"));
            if (read.State == HomeReadState.Ok) all.AddRange(read.Items);
        }
        db.Hints.Load(all);
    }

    private sealed record Row(long RootId, string RelPath, string Uid, string AudioHash, long AddedTicks);

    public IReadOnlyList<HomeItem> Export()
    {
        var volumePath = roots.ToDictionary(r => r.Id, r => r.VolumePath);
        using var c = db.Open();
        var items = new List<HomeItem>();
        foreach (var r in c.Query<Row>("SELECT root_id AS RootId, rel_path AS RelPath, uid AS Uid, audio_hash AS AudioHash, added_ticks AS AddedTicks FROM tracks WHERE uid <> ''"))
        {
            if (!volumePath.TryGetValue(r.RootId, out var vp)) continue;
            var v = new JsonObject { ["uid"] = r.Uid, ["hash"] = r.AudioHash, ["added"] = r.AddedTicks };
            items.Add(new HomeItem(HomeKeys.Track(vp, r.RelPath), 1, false, v.ToJsonString()));
        }
        foreach (var (table, make) in new (string, Func<string, string>)[] { ("albums", HomeKeys.Album), ("artists", HomeKeys.Artist) })
            foreach (var (uid, key) in c.Query<(string, string)>($"SELECT uid, key FROM {table}"))
                items.Add(new HomeItem(make(key), 1, false, new JsonObject { ["uid"] = uid }.ToJsonString()));
        return items;
    }

    /// <summary>
    /// The disk's ids win: a local song, album or artist with another id adopts the disk's (favorites follow).
    /// </summary>
    public void Import(IReadOnlyList<HomeItem> newer)
    {
        var volumePath = roots.ToDictionary(r => r.Id, r => r.VolumePath);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var local = c.Query<(long Id, long RootId, string RelPath, string Uid)>("SELECT id, root_id, rel_path, uid FROM tracks", transaction: tx)
            .Where(t => volumePath.ContainsKey(t.RootId))
            .ToDictionary(t => HomeKeys.Track(volumePath[t.RootId], t.RelPath));
        foreach (var i in newer.Where(i => !i.Deleted))
        {
            string? uid;
            try { uid = JsonNode.Parse(i.ValueJson)?["uid"]?.GetValue<string>(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
            if (string.IsNullOrEmpty(uid)) continue;
            if (i.Key.StartsWith("t|") && local.TryGetValue(i.Key, out var t) && t.Uid != uid && !Taken(c, tx, "tracks", uid))
            {
                Remap(c, tx, "tracks", "uid", t.Uid, uid, FavoriteType.Track);
            }
            else if (i.Key.StartsWith("al|") || i.Key.StartsWith("ar|"))
            {
                var (table, column, type) = i.Key.StartsWith("al|") ? ("albums", "album_uid", FavoriteType.Album) : ("artists", "artist_uid", FavoriteType.Artist);
                var key = i.Key[3..];
                var old = c.ExecuteScalar<string?>($"SELECT uid FROM {table} WHERE key = @key", new { key }, tx);
                if (old != null && old != uid && !Taken(c, tx, table, uid)) Remap(c, tx, table, column, old, uid, type);
            }
        }
        tx.Commit();
    }

    private static bool Taken(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string table, string uid) =>
        c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {table} WHERE uid = @uid", new { uid }, tx) > 0;

    private static void Remap(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string table, string trackColumn, string oldUid, string newUid, string favoriteType)
    {
        if (table != "tracks") c.Execute($"UPDATE tracks SET {trackColumn} = @newUid WHERE {trackColumn} = @oldUid", new { oldUid, newUid }, tx);
        c.Execute($"UPDATE {table} SET uid = @newUid WHERE uid = @oldUid", new { oldUid, newUid }, tx);
        // A favorite keeps its change time; the disk may already have one under the new id (the merge sorts that out).
        c.Execute("UPDATE OR IGNORE favorites SET uid = @newUid WHERE type = @favoriteType AND uid = @oldUid", new { oldUid, newUid, favoriteType }, tx);
    }
}
