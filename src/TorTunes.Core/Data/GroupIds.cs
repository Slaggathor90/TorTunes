using Dapper;
using Microsoft.Data.Sqlite;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Data;

/// <summary>
/// Stable ids for albums and artists (SYNC-FORMAT "IDs"). Each album/artist row has a uid and its current grouping key
/// (album: Album Artist/Artist + Album; artist: Album Artist/Artist, both normalized). Every track remembers its
/// album and artist uid, so when tags change we can tell a rename from a move:
/// <list type="bullet">
/// <item>every track of a group now has the same new key → the group was renamed: its uid moves to the new key
/// (or, if another group already has that key, the tracks join that group);</item>
/// <item>only some tracks changed → those tracks join (or create) the group with their new key.</item>
/// </list>
/// </summary>
public static class GroupIds
{
    public static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N");

    public static string ArtistKey(Track t) => Grouping.ArtistOf(t).ToUpperInvariant();

    private sealed record Kind(string Table, string Column, string Prefix, Func<Track, string> Key, Action<Track, string> Set);

    private static readonly Kind[] Kinds =
    [
        new("albums", "album_uid", "al_", Grouping.AlbumKey, (t, uid) => t.AlbumUid = uid),
        new("artists", "artist_uid", "ar_", ArtistKey, (t, uid) => t.ArtistUid = uid),
    ];

    /// <summary>
    /// Gives the (just saved) tracks the right album and artist uids, and sets them on the passed objects.
    /// Run inside the transaction that saved the tracks.
    /// </summary>
    public static void Assign(SqliteConnection c, SqliteTransaction tx, IReadOnlyCollection<Track> tracks, Home.IdHints? hints = null)
    {
        if (tracks.Count == 0) return;
        foreach (var kind in Kinds) Assign(c, tx, tracks, kind, hints);
    }

    private static void Assign(SqliteConnection c, SqliteTransaction tx, IReadOnlyCollection<Track> tracks, Kind k, Home.IdHints? hints)
    {
        // Small tables: load them whole rather than sending thousands of ids.
        var keyOf = c.Query<(string Uid, string Key)>($"SELECT uid, key FROM {k.Table}", transaction: tx).ToDictionary(r => r.Uid, r => r.Key);
        var uidOf = keyOf.ToDictionary(kv => kv.Value, kv => kv.Key);
        var current = c.Query<(long Id, string Uid)>($"SELECT id, {k.Column} FROM tracks", transaction: tx).ToDictionary(r => r.Id, r => r.Uid);
        var members = current.Values.Where(u => u.Length > 0).GroupBy(u => u).ToDictionary(g => g.Key, g => g.Count());

        string GetOrCreate(string key)
        {
            if (uidOf.TryGetValue(key, out var uid)) return uid;
            // The library disk may already know this album/artist under an id from another computer.
            var known = k.Table == "albums" ? hints?.ForAlbum(key) : hints?.ForArtist(key);
            uid = known != null && !keyOf.ContainsKey(known) ? known : NewId(k.Prefix);
            c.Execute($"INSERT INTO {k.Table}(uid, key) VALUES (@uid, @key)", new { uid, key }, tx);
            uidOf[key] = uid;
            keyOf[uid] = key;
            return uid;
        }

        var assign = new Dictionary<Track, string>();
        var moved = new List<(Track Track, string Old, string NewKey)>();
        foreach (var t in tracks)
        {
            var key = k.Key(t);
            var old = current.GetValueOrDefault(t.Id, "");
            if (old.Length > 0 && keyOf.TryGetValue(old, out var oldKey))
            {
                if (oldKey == key) { k.Set(t, old); continue; }
                moved.Add((t, old, key));
            }
            else assign[t] = GetOrCreate(key);
        }

        foreach (var g in moved.GroupBy(m => m.Old))
        {
            var keys = g.Select(m => m.NewKey).Distinct().ToList();
            bool wholeGroup = keys.Count == 1 && members.GetValueOrDefault(g.Key) == g.Count();
            if (!wholeGroup)
            {
                foreach (var m in g) assign[m.Track] = GetOrCreate(m.NewKey);
                continue;
            }
            var newKey = keys[0];
            if (uidOf.TryGetValue(newKey, out var existing) && members.GetValueOrDefault(existing) > 0)
            {
                // Renamed onto a group that already has songs: join it.
                foreach (var m in g) assign[m.Track] = existing;
                continue;
            }
            // Renamed: the uid follows the group to its new key. A leftover empty row with that key makes way.
            if (existing != null) c.Execute($"DELETE FROM {k.Table} WHERE uid = @existing", new { existing }, tx);
            c.Execute($"UPDATE {k.Table} SET key = @newKey WHERE uid = @uid", new { newKey, uid = g.Key }, tx);
            uidOf.Remove(keyOf[g.Key]);
            keyOf[g.Key] = newKey;
            uidOf[newKey] = g.Key;
            foreach (var m in g) k.Set(m.Track, g.Key);
        }

        foreach (var (t, uid) in assign)
        {
            var old = current.GetValueOrDefault(t.Id, "");
            if (old.Length > 0) members[old] = members.GetValueOrDefault(old) - 1;
            members[uid] = members.GetValueOrDefault(uid) + 1;
            c.Execute($"UPDATE tracks SET {k.Column} = @uid WHERE id = @id", new { uid, id = t.Id }, tx);
            k.Set(t, uid);
        }
    }
}
