using System.Collections.Concurrent;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.Core.Library;

public sealed record ScanProgress(int Processed, int Total, string? CurrentFile);

public sealed record ScanResult(int Added, int Updated, int Removed, int Unchanged, IReadOnlyList<(string Path, string Error)> Errors);

/// <summary>Scans library roots and keeps the tracks table in step with the disk. Never writes to audio files.</summary>
public sealed class LibraryScanner(LibraryDb db)
{
    private readonly TrackRepository _tracks = new(db);
    private readonly RootRepository _roots = new(db);
    private readonly RemovedPathsRepository _removed = new(db);

    public event EventHandler? LibraryChanged;

    /// <summary>
    /// Takes songs out of the library (and with them their playlist entries and play history). With
    /// <paramref name="keepOut"/>, the files are still on disk and are remembered so scans don't add them back.
    /// Never touches the files themselves.
    /// </summary>
    public void RemoveFromLibrary(IReadOnlyList<string> paths, bool keepOut)
    {
        if (paths.Count == 0) return;
        if (keepOut) _removed.Add(paths, DateTime.UtcNow);
        _tracks.DeleteByPaths(paths);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Library folders were found on their disk under a new path (raised before scanning, off the UI thread).</summary>
    public event EventHandler<IReadOnlyList<RootMove>>? RootsMoved;

    public async Task<ScanResult> ScanAllAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default, bool force = false)
    {
        // First follow folders whose drive letter changed, so their songs aren't seen as removed and re-added.
        var moves = await Task.Run(_roots.Relocate, ct);
        if (moves.Count > 0) RootsMoved?.Invoke(this, moves);

        int added = 0, updated = 0, removed = 0, unchanged = 0;
        var errors = new List<(string, string)>();
        foreach (var root in _roots.GetAll())
        {
            var r = await ScanRootAsync(root, progress, ct, force);
            added += r.Added; updated += r.Updated; removed += r.Removed; unchanged += r.Unchanged;
            errors.AddRange(r.Errors);
        }
        return new ScanResult(added, updated, removed, unchanged, errors);
    }

    public Task<ScanResult> ScanRootAsync(LibraryRoot root, IProgress<ScanProgress>? progress = null, CancellationToken ct = default, bool force = false) =>
        Task.Run(() => ScanRoot(root, progress, ct, force), ct);

    private ScanResult ScanRoot(LibraryRoot root, IProgress<ScanProgress>? progress, CancellationToken ct, bool force)
    {
        // A missing folder usually means an unplugged drive: leave its songs (and playlists) alone until it's back.
        if (!Directory.Exists(root.Path))
            return new ScanResult(0, 0, 0, 0, [(root.Path, "Folder not available (drive disconnected?); its songs were kept.")]);

        var known = _tracks.GetByRoot(root.Id).ToDictionary(t => PathUtil.Key(t.Path));
        var onDisk = Directory.EnumerateFiles(root.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System })
            .Where(TagReader.IsSupported)
            .ToList();

        // A folder that is there but shows no songs at all while we know many (a network share that dropped, a disk still
        // waking up) is not a library that was emptied: keep everything until files show up again.
        if (onDisk.Count == 0 && known.Count > 0)
            return new ScanResult(0, 0, 0, 0, [(root.Path, "No songs found in the folder (is the disk or network drive ready?); its songs were kept.")]);

        var seen = new HashSet<string>();
        var toRead = new List<string>();
        var removed = _removed.Keys();
        int unchanged = 0;
        foreach (var path in onDisk)
        {
            var key = PathUtil.Key(path);
            if (removed.Contains(key)) continue; // deleted from the library, file kept
            if (!seen.Add(key)) continue;
            if (!force && known.TryGetValue(key, out var existing))
            {
                var fi = new FileInfo(path);
                if (fi.Length == existing.Size && fi.LastWriteTimeUtc.Ticks == existing.MtimeTicks)
                {
                    unchanged++;
                    continue;
                }
            }
            toRead.Add(path);
        }

        var results = new ConcurrentBag<Track>();
        var errors = new ConcurrentBag<(string, string)>();
        int processed = 0;
        progress?.Report(new ScanProgress(0, toRead.Count, null));
        Parallel.ForEach(toRead, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, path =>
        {
            using var _bg = BackgroundWork.Enter(); // playback comes first
            try
            {
                var t = TagReader.Read(path);
                t.RootId = root.Id;
                t.RelPath = PathUtil.Relative(root.Path, path);
                results.Add(t);
            }
            catch (Exception ex)
            {
                errors.Add((path, ex.Message));
            }
            var n = Interlocked.Increment(ref processed);
            if (n % 25 == 0 || n == toRead.Count) progress?.Report(new ScanProgress(n, toRead.Count, path));
        });

        int added = results.Count(t => !known.ContainsKey(PathUtil.Key(t.Path)));
        int updated = results.Count - added;

        // Gone first, so a moved file can take over its old id (see CarryOver) without two rows sharing it.
        var goneTracks = known.Where(kv => !seen.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        Remember(goneTracks);
        var gone = goneTracks.Select(t => t.Path).ToList();
        _tracks.DeleteByPaths(gone);
        var fresh = results.Where(t => !known.ContainsKey(PathUtil.Key(t.Path))).ToList();
        CarryOver(fresh);
        AdoptDiskIds(fresh, _roots.GetAll());
        _tracks.Upsert(results.ToList());

        if (results.Count > 0 || gone.Count > 0) LibraryChanged?.Invoke(this, EventArgs.Empty);
        return new ScanResult(added, updated, gone.Count, unchanged, errors.ToList());
    }

    /// <summary>Re-reads specific files (used by the watcher and after tag edits).</summary>
    public void RefreshFiles(IEnumerable<string> paths)
    {
        var roots = _roots.GetAll();
        var upserts = new List<Track>();
        var deletes = new List<string>();
        var removed = _removed.Keys();
        bool Wanted(string f) => TagReader.IsSupported(f) && !removed.Contains(PathUtil.Key(f));
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var root = roots.FirstOrDefault(r => PathUtil.IsSameOrInside(path, r.Path));
            if (root == null) continue;
            if (Directory.Exists(path))
            {
                // A folder appeared or was renamed: pick up everything inside.
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(Wanted))
                    TryRead(f, root, upserts);
                continue;
            }
            if (!File.Exists(path))
            {
                deletes.Add(path);
                continue;
            }
            if (Wanted(path)) TryRead(path, root, upserts);
        }

        foreach (var d in deletes)
        {
            Remember(_tracks.GetUnderFolder(d));
            _tracks.DeleteByPaths([d]);
            _tracks.DeleteUnderFolder(d); // a deleted/renamed folder
        }
        var fresh = upserts.Where(t => _tracks.GetByPath(t.Path) == null).ToList();
        CarryOver(fresh);
        AdoptDiskIds(fresh, roots);
        _tracks.Upsert(upserts);
        if (upserts.Count > 0 || deletes.Count > 0) LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- moved files keep their id ----------

    /// <summary>How long a vanished song's id waits for the same audio to turn up under another name.</summary>
    private static readonly TimeSpan CarryOverWindow = TimeSpan.FromMinutes(10);

    private readonly Lock _goneLock = new();
    private readonly Dictionary<string, (string Uid, long AddedTicks, DateTime At)> _recentlyGone = [];

    /// <summary>Remembers songs that left the library by disappearing from disk (not ones the user removed).</summary>
    private void Remember(IEnumerable<Track> gone)
    {
        lock (_goneLock)
        {
            var now = DateTime.UtcNow;
            foreach (var t in gone.Where(t => t.AudioHash.Length > 0 && t.Uid.Length > 0))
                _recentlyGone[t.AudioHash] = (t.Uid, t.AddedTicks, now);
            foreach (var old in _recentlyGone.Where(kv => now - kv.Value.At > CarryOverWindow).Select(kv => kv.Key).ToList())
                _recentlyGone.Remove(old);
        }
    }

    /// <summary>
    /// A "new" song with the same audio as one that just vanished is that song, moved or renamed outside the app:
    /// it keeps its id (and with it its favorite) and its date added.
    /// </summary>
    private void CarryOver(IEnumerable<Track> newTracks)
    {
        lock (_goneLock)
        {
            foreach (var t in newTracks)
            {
                if (t.AudioHash.Length == 0 || !_recentlyGone.Remove(t.AudioHash, out var g)) continue;
                if (DateTime.UtcNow - g.At > CarryOverWindow) continue;
                t.Uid = g.Uid;
                t.AddedTicks = g.AddedTicks;
            }
        }
    }

    /// <summary>A new song the library disk already has an id for (made on another computer) takes that id and date added.</summary>
    private void AdoptDiskIds(IEnumerable<Track> newTracks, IReadOnlyCollection<LibraryRoot> roots)
    {
        var byId = roots.ToDictionary(r => r.Id);
        var home = Home.HomeKeys.HomeOf(roots);
        foreach (var t in newTracks.Where(t => t.Uid.Length == 0))
            if (byId.TryGetValue(t.RootId, out var r) && db.Hints.ForTrack(Home.HomeKeys.BaseOf(r, home), r.VolumePath, t.RelPath, t.AudioHash) is { } h)
            {
                t.Uid = h.Uid;
                if (h.Added > 0) t.AddedTicks = h.Added;
            }
    }

    private static void TryRead(string path, LibraryRoot root, List<Track> into)
    {
        try
        {
            var t = TagReader.Read(path);
            t.RootId = root.Id;
            t.RelPath = PathUtil.Relative(root.Path, path);
            into.Add(t);
        }
        catch (IOException)
        {
            // File still being written; the watcher will fire again.
        }
        catch (Exception)
        {
            // Unreadable file: skip.
        }
    }
}
