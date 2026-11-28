using Dapper;
using TorTunes.Core.Models;

namespace TorTunes.Core.Data;

public sealed class NestedRootException(string message) : Exception(message);

public sealed class RootRepository(LibraryDb db)
{
    public IReadOnlyList<LibraryRoot> GetAll()
    {
        using var c = db.Open();
        return c.Query<LibraryRoot>("SELECT id, path FROM roots ORDER BY path").AsList();
    }

    /// <summary>
    /// Adds a library root. Re-adding the same folder returns the existing root (no duplicates).
    /// A folder inside an existing root, or containing one, is rejected (SPEC §3).
    /// </summary>
    public LibraryRoot Add(string path)
    {
        var norm = PathUtil.Normalize(path);
        var key = PathUtil.Key(norm);
        using var c = db.Open();
        var existing = c.QuerySingleOrDefault<LibraryRoot>("SELECT id, path FROM roots WHERE path_key = @key", new { key });
        if (existing != null) return existing;

        foreach (var r in c.Query<LibraryRoot>("SELECT id, path FROM roots"))
        {
            if (PathUtil.IsSameOrInside(norm, r.Path))
                throw new NestedRootException($"\"{norm}\" is inside the library folder \"{r.Path}\" already.");
            if (PathUtil.IsSameOrInside(r.Path, norm))
                throw new NestedRootException($"\"{norm}\" contains the library folder \"{r.Path}\". Remove that one first.");
        }

        var id = c.ExecuteScalar<long>("INSERT INTO roots(path, path_key) VALUES (@norm, @key) RETURNING id", new { norm, key });
        return new LibraryRoot { Id = id, Path = norm };
    }

    /// <summary>Removes the root and all its tracks from the DB. Files on disk are untouched.</summary>
    public void Remove(long rootId)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM roots WHERE id = @rootId", new { rootId });
    }
}
