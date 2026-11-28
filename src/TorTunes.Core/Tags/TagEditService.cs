using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tags;

public sealed record CoverOptions(bool Resize = true, int MaxPx = 1000, int JpegQuality = 90, bool WriteFolderCover = false);

public sealed record TagEditResult(int Saved, IReadOnlyList<(string Path, string Error)> Errors);

/// <summary>
/// Applies tag edits to a batch of tracks, refreshes their library rows right away (no stale views),
/// and remembers the previous tags of the most recent batch for undo.
/// </summary>
public sealed class TagEditService(LibraryScanner scanner)
{
    private readonly Lock _lock = new();
    private List<TagSnapshot>? _undo;
    private List<(string Path, byte[]? Previous)>? _undoFolderCovers;

    public bool CanUndo { get { lock (_lock) return _undo is { Count: > 0 }; } }
    public int UndoCount { get { lock (_lock) return _undo?.Count ?? 0; } }

    /// <summary>Drops the undo history (after files were renamed, the old snapshots point at paths that are gone).</summary>
    public void ForgetUndo()
    {
        lock (_lock) { _undo = null; _undoFolderCovers = null; }
    }

    /// <summary>Prepares cover bytes per the options (resize to max N px as JPEG).</summary>
    public static byte[] PrepareCover(byte[] image, CoverOptions o) =>
        o.Resize ? ImageTools.FitJpeg(image, o.MaxPx, o.JpegQuality) : image;

    public Task<TagEditResult> ApplyAsync(IReadOnlyList<Track> tracks, TagChanges changes, CoverOptions? coverOptions = null,
        IProgress<int>? progress = null, CancellationToken ct = default) =>
        ApplyEachAsync(tracks.Select(t => (t, changes)).ToList(), coverOptions, progress, ct);

    /// <summary>
    /// Applies a different set of changes to each track (the online lookup gives every song its own title and number),
    /// as one batch that a single Undo reverts.
    /// </summary>
    public Task<TagEditResult> ApplyEachAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, CoverOptions? coverOptions = null,
        IProgress<int>? progress = null, CancellationToken ct = default) => Task.Run(() =>
    {
        edits = edits.Where(e => !e.Changes.IsEmpty).ToList();
        if (edits.Count == 0) return new TagEditResult(0, []);
        var o = coverOptions ?? new CoverOptions();
        // Resize each distinct cover image once, however many files it goes into.
        var prepared = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var (_, c) in edits)
        {
            if (c.Cover == null) continue;
            if (!prepared.TryGetValue(c.Cover, out var ready))
            {
                prepared[c.Cover] = ready = PrepareCover(c.Cover, o);
                prepared[ready] = ready; // the same TagChanges object may be shared by many tracks
            }
            c.Cover = ready;
        }

        var snapshots = new List<TagSnapshot>();
        var errors = new List<(string, string)>();
        var done = new List<string>();
        int i = 0;
        foreach (var (t, changes) in edits)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var snap = TagWriter.Snapshot(t.Path);
                TagWriter.Apply(t.Path, changes);
                snapshots.Add(snap);
                done.Add(t.Path);
            }
            catch (Exception ex)
            {
                errors.Add((t.Path, ex.Message));
            }
            progress?.Report(++i);
        }

        var folderCovers = new List<(string, byte[]?)>();
        if (o.WriteFolderCover)
        {
            foreach (var (dir, cover) in edits.Where(e => e.Changes.Cover != null)
                         .Select(e => (Dir: Path.GetDirectoryName(e.Track.Path)!, e.Changes.Cover!))
                         .DistinctBy(x => x.Dir, StringComparer.OrdinalIgnoreCase))
            {
                var p = Path.Combine(dir, "cover.jpg");
                try
                {
                    folderCovers.Add((p, File.Exists(p) ? File.ReadAllBytes(p) : null));
                    var jpg = ImageTools.FitJpeg(cover, o.Resize ? o.MaxPx : 100_000, o.JpegQuality);
                    WriteFileAtomically(p, jpg);
                }
                catch (Exception ex) { errors.Add((p, ex.Message)); }
            }
        }

        lock (_lock)
        {
            _undo = snapshots;
            _undoFolderCovers = folderCovers;
        }
        scanner.RefreshFiles(done);
        return new TagEditResult(done.Count, errors);
    }, ct);

    /// <summary>Restores the tags (and folder covers) from before the most recent edit batch.</summary>
    public Task<TagEditResult> UndoAsync() => Task.Run(() =>
    {
        List<TagSnapshot>? snaps;
        List<(string Path, byte[]? Previous)>? covers;
        lock (_lock)
        {
            snaps = _undo;
            covers = _undoFolderCovers;
            _undo = null;
            _undoFolderCovers = null;
        }
        if (snaps == null) return new TagEditResult(0, []);

        var errors = new List<(string, string)>();
        var done = new List<string>();
        foreach (var s in snaps)
        {
            try { TagWriter.Restore(s); done.Add(s.Path); }
            catch (Exception ex) { errors.Add((s.Path, ex.Message)); }
        }
        foreach (var (path, previous) in covers ?? [])
        {
            try
            {
                if (previous == null) File.Delete(path);
                else WriteFileAtomically(path, previous);
            }
            catch (Exception ex) { errors.Add((path, ex.Message)); }
        }
        scanner.RefreshFiles(done);
        return new TagEditResult(done.Count, errors);
    });

    private static void WriteFileAtomically(string path, byte[] data)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }
}
