using Dapper;
using Microsoft.Data.Sqlite;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Data;

public sealed class NestedRootException(string message) : Exception(message);

public sealed class RootRepository(LibraryDb db)
{
    private const string Columns = "id, path, volume_id AS VolumeId, volume_path AS VolumePath";

    public IReadOnlyList<LibraryRoot> GetAll()
    {
        using var c = db.Open();
        return GetAll(c);
    }

    private static List<LibraryRoot> GetAll(SqliteConnection c) =>
        c.Query<LibraryRoot>($"SELECT {Columns} FROM roots ORDER BY path").AsList();

    /// <summary>
    /// Adds a library root. Re-adding the same folder returns the existing root (no duplicates).
    /// A folder inside an existing root, or containing one, is rejected (SPEC §3).
    /// The folder's disk is remembered, so it's found again if the drive letter changes (see <see cref="Relocate"/>).
    /// </summary>
    public LibraryRoot Add(string path)
    {
        var norm = PathUtil.Normalize(path);
        var key = PathUtil.Key(norm);
        using var c = db.Open();
        var existing = c.QuerySingleOrDefault<LibraryRoot>($"SELECT {Columns} FROM roots WHERE path_key = @key", new { key });
        if (existing != null) return existing;

        foreach (var r in GetAll(c))
        {
            if (PathUtil.IsSameOrInside(norm, r.Path))
                throw new NestedRootException($"\"{norm}\" is inside the library folder \"{r.Path}\" already.");
            if (PathUtil.IsSameOrInside(r.Path, norm))
                throw new NestedRootException($"\"{norm}\" contains the library folder \"{r.Path}\". Remove that one first.");
        }

        var (volumeId, volumePath) = Locate(norm);
        var id = c.ExecuteScalar<long>(
            "INSERT INTO roots(path, path_key, volume_id, volume_path) VALUES (@norm, @key, @volumeId, @volumePath) RETURNING id",
            new { norm, key, volumeId, volumePath });
        return new LibraryRoot { Id = id, Path = norm, VolumeId = volumeId, VolumePath = volumePath };
    }

    /// <summary>
    /// Makes the library's music folder (where its library file is) this database's library folder. A new database gets it
    /// added. A database whose folder was somewhere else (a backup disk, another drive letter, a network share) has that
    /// folder and all its songs moved to the new path; the songs keep their ids. Returns null when this database has several
    /// folders and none of them is that one (nothing is changed then).
    /// </summary>
    public LibraryRoot? SetLibraryFolder(string path)
    {
        var norm = PathUtil.Normalize(path);
        var key = PathUtil.Key(norm);
        using var c = db.Open();
        var all = GetAll(c);
        if (all.Count == 0) return Add(path);
        var same = all.FirstOrDefault(r => PathUtil.Key(r.Path) == key);
        if (same == null)
        {
            if (all.Count > 1) return null;
            Move(c, all[0].Id, norm);
            same = all[0];
        }
        var (volumeId, volumePath) = Locate(norm);
        c.Execute("UPDATE roots SET volume_id = @volumeId, volume_path = @volumePath WHERE id = @Id", new { volumeId, volumePath, same.Id });
        return c.QuerySingle<LibraryRoot>($"SELECT {Columns} FROM roots WHERE id = @Id", new { same.Id });
    }

    /// <summary>Removes the root and all its tracks from the DB. Files on disk are untouched.</summary>
    public void Remove(long rootId)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM roots WHERE id = @rootId", new { rootId });
    }

    /// <summary>
    /// Finds library folders whose disk is now somewhere else (a new drive letter) and moves them, with all their songs,
    /// to the new path. The songs keep their IDs, so playlists, dates added and so on stay. Folders whose disk isn't
    /// connected are left alone. Older folders without a remembered disk get one while their disk is connected.
    /// </summary>
    public IReadOnlyList<RootMove> Relocate()
    {
        if (Volumes.Locator is not { } locator) return [];
        var moves = new List<RootMove>();
        using var c = db.Open();
        foreach (var r in GetAll(c))
        {
            if (r.VolumeId.Length == 0)
            {
                if (!Directory.Exists(r.Path)) continue;
                var (volumeId, volumePath) = Locate(r.Path);
                if (volumeId.Length > 0)
                    c.Execute("UPDATE roots SET volume_id = @volumeId, volume_path = @volumePath WHERE id = @Id", new { volumeId, volumePath, r.Id });
                continue;
            }

            // Still where it was (and it's still the same disk there)?
            if (Directory.Exists(r.Path) && locator.IdOf(r.Path) == r.VolumeId) continue;
            if (locator.RootOf(r.VolumeId) is not { } diskRoot) continue; // disk not connected
            var now = PathUtil.Normalize(Path.Combine(diskRoot, r.VolumePath));
            if (PathUtil.Key(now) == PathUtil.Key(r.Path) || !Directory.Exists(now)) continue;
            if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM roots WHERE path_key = @key", new { key = PathUtil.Key(now) }) > 0) continue;

            Move(c, r.Id, now);
            moves.Add(new RootMove(r.Id, r.Path, now));
        }
        return moves;
    }

    /// <summary>Points the root and every song in it at the new folder (songs keep their path inside the folder).</summary>
    private static void Move(SqliteConnection c, long rootId, string newPath)
    {
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE roots SET path = @newPath, path_key = @key WHERE id = @rootId",
            new { newPath, key = PathUtil.Key(newPath), rootId }, tx);
        var tracks = c.Query<(long Id, string RelPath)>("SELECT id, rel_path FROM tracks WHERE root_id = @rootId", new { rootId }, tx).AsList();
        foreach (var (id, rel) in tracks)
        {
            var path = PathUtil.Normalize(Path.Combine(newPath, rel));
            c.Execute("UPDATE tracks SET path = @path, path_key = @key WHERE id = @id", new { path, key = PathUtil.Key(path), id }, tx);
        }
        tx.Commit();
    }

    /// <summary>The folder's disk and its path inside it, or empty strings if the disk can't be told.</summary>
    private static (string VolumeId, string VolumePath) Locate(string folder)
    {
        if (Volumes.Locator is not { } locator || locator.IdOf(folder) is not { } id || locator.RootOf(id) is not { } diskRoot)
            return ("", "");
        var inside = Path.GetRelativePath(diskRoot, folder);
        if (inside.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(inside)) return ("", ""); // not on that disk after all
        return (id, inside == "." ? "" : inside);
    }
}
