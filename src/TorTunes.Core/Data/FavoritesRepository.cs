using Dapper;

namespace TorTunes.Core.Data;

/// <summary>What a favorite is attached to; the names match "type" in favorites.json (SYNC-FORMAT.md).</summary>
public static class FavoriteType
{
    public const string Track = "track";
    public const string Album = "album";
    public const string Artist = "artist";

    public static bool IsKnown(string type) => type is Track or Album or Artist;
}

/// <summary>One favorite (or un-favorite) and when it was last changed, in UTC ticks.</summary>
public sealed record FavoriteItem(string Type, string Uid, bool Favorite, long ChangedTicks);

/// <summary>
/// Favorites live only in the database, keyed by stable id, never in tags (CLAUDE.md rule 2a). Un-favorites are kept
/// (favorite = false) so a removal made on one side reaches the other.
/// </summary>
public sealed class FavoritesRepository(LibraryDb db)
{
    public event EventHandler? Changed;

    public IReadOnlyList<FavoriteItem> GetAll()
    {
        using var c = db.Open();
        return c.Query<(string Type, string Uid, long Favorite, long ChangedTicks)>("SELECT type, uid, favorite, changed_ticks FROM favorites")
            .Select(r => new FavoriteItem(r.Type, r.Uid, r.Favorite != 0, r.ChangedTicks)).ToList();
    }

    public FavoriteItem? Get(string type, string uid)
    {
        using var c = db.Open();
        var r = c.QuerySingleOrDefault<(string Type, string Uid, long Favorite, long ChangedTicks)?>(
            "SELECT type, uid, favorite, changed_ticks FROM favorites WHERE type = @type AND uid = @uid", new { type, uid });
        return r is { } x ? new FavoriteItem(x.Type, x.Uid, x.Favorite != 0, x.ChangedTicks) : null;
    }

    public bool IsFavorite(string type, string uid) => Get(type, uid)?.Favorite == true;

    /// <summary>The ids of one type that are currently favorites.</summary>
    public HashSet<string> FavoriteIds(string type)
    {
        using var c = db.Open();
        return c.Query<string>("SELECT uid FROM favorites WHERE type = @type AND favorite = 1", new { type }).ToHashSet();
    }

    /// <summary>Hearts or un-hearts an item, stamped with <paramref name="at"/> (default: now, UTC), to the whole second.</summary>
    public void Set(string type, string uid, bool favorite, DateTime? at = null)
    {
        if (!FavoriteType.IsKnown(type)) throw new ArgumentException($"Unknown favorite type \"{type}\".", nameof(type));
        var ticks = WholeSeconds((at ?? DateTime.UtcNow).ToUniversalTime().Ticks);
        using (var c = db.Open())
            Save(c, null, new FavoriteItem(type, uid, favorite, ticks));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The merge rule (SYNC-FORMAT.md): per item, the newer change wins; on a tie the desktop wins. Items found on
    /// one side only are kept, un-favorites included.
    /// </summary>
    public static List<FavoriteItem> Merge(IEnumerable<FavoriteItem> desktop, IEnumerable<FavoriteItem> card)
    {
        var result = desktop.GroupBy(i => (i.Type, i.Uid)).ToDictionary(g => g.Key, g => g.MaxBy(i => i.ChangedTicks)!);
        foreach (var i in card)
            if (!result.TryGetValue((i.Type, i.Uid), out var mine) || i.ChangedTicks > mine.ChangedTicks)
                result[(i.Type, i.Uid)] = i;
        return result.Values.ToList();
    }

    /// <summary>
    /// Merges favorites read from the card into the database. Returns how many items the card changed or added.
    /// Unknown types and empty ids are ignored.
    /// </summary>
    public int MergeFrom(IEnumerable<FavoriteItem> card)
    {
        var mine = GetAll().ToDictionary(i => (i.Type, i.Uid));
        var incoming = card.Where(i => FavoriteType.IsKnown(i.Type) && i.Uid.Length > 0).ToList();
        var merged = Merge(mine.Values, incoming);
        var changed = merged.Where(i => !mine.TryGetValue((i.Type, i.Uid), out var m) || m != i).ToList();
        if (changed.Count == 0) return 0;
        using (var c = db.Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var i in changed) Save(c, tx, i);
            tx.Commit();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return changed.Count;
    }

    private static long WholeSeconds(long ticks) => ticks - ticks % TimeSpan.TicksPerSecond;

    private static void Save(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction? tx, FavoriteItem i) =>
        c.Execute("""
            INSERT INTO favorites(type, uid, favorite, changed_ticks) VALUES (@Type, @Uid, @Favorite, @ChangedTicks)
            ON CONFLICT(type, uid) DO UPDATE SET favorite = excluded.favorite, changed_ticks = excluded.changed_ticks
            """, new { i.Type, i.Uid, Favorite = i.Favorite ? 1 : 0, i.ChangedTicks }, tx);
}
