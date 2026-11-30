using Dapper;

namespace TorTunes.Core.Data;

/// <summary>
/// Files the user deleted from the library but kept on disk. Scans and the folder watcher skip them, so they
/// don't come back by themselves; <see cref="Restore"/> lets them back in.
/// </summary>
public sealed class RemovedPathsRepository(LibraryDb db)
{
    public void Add(IEnumerable<string> paths, DateTime removedUtc)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var p in paths)
            c.Execute("INSERT OR REPLACE INTO removed_paths(path_key, path, removed_ticks) VALUES (@key, @p, @ticks)",
                new { key = PathUtil.Key(p), p, ticks = removedUtc.ToUniversalTime().Ticks }, tx);
        tx.Commit();
    }

    /// <summary>Path keys (see <see cref="PathUtil.Key"/>) of every removed file.</summary>
    public HashSet<string> Keys()
    {
        using var c = db.Open();
        return c.Query<string>("SELECT path_key FROM removed_paths").ToHashSet();
    }

    public int Count()
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM removed_paths");
    }

    /// <summary>Lets these files back in (e.g. a file imported to the same place again).</summary>
    public void Restore(IEnumerable<string> paths)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var p in paths) c.Execute("DELETE FROM removed_paths WHERE path_key = @key", new { key = PathUtil.Key(p) }, tx);
        tx.Commit();
    }

    /// <summary>Lets every removed file back in. Returns their paths (a rescan picks them up).</summary>
    public List<string> RestoreAll()
    {
        using var c = db.Open();
        var paths = c.Query<string>("SELECT path FROM removed_paths").AsList();
        c.Execute("DELETE FROM removed_paths");
        return paths;
    }
}
