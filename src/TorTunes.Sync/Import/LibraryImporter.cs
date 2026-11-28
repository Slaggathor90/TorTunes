using TorTunes.Core;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Import;

public sealed record ImportProgress(int Done, int Total, string? CurrentFile, TimeSpan? Remaining, double BytesPerSecond);

public sealed record ImportedFile(ImportItem Item, string Path);

public sealed record ImportResult(IReadOnlyList<ImportedFile> Imported, IReadOnlyList<(ImportItem Item, string Error)> Failed,
    IReadOnlyList<string> CreatedFolders, bool Cancelled)
{
    public string Summary =>
        (Cancelled ? "Stopped. " : "") + $"Imported {Imported.Count} {(Imported.Count == 1 ? "song" : "songs")}" +
        (Failed.Count > 0 ? $", {Failed.Count} failed" : "") + ".";
}

/// <summary>
/// Copies or converts planned files into the library folder. Every file is written to a hidden temp file next to
/// its final name and renamed when complete, so a stop or crash never leaves a half-written song in the library.
/// The source files are only read.
/// </summary>
public sealed class LibraryImporter(Converter? converter)
{
    public Task<ImportResult> RunAsync(ImportPlan plan, IProgress<ImportProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var items = plan.ToImport.ToList();
            var imported = new List<ImportedFile>();
            var failed = new List<(ImportItem, string)>();
            var created = new List<string>();
            var eta = new SyncEta(items.Sum(i => i.EstimatedSize));
            eta.Start();
            bool cancelled = false;

            for (int n = 0; n < items.Count; n++)
            {
                var item = items[n];
                progress?.Report(new ImportProgress(n, items.Count, item.DestRelPath, eta.Remaining, eta.BytesPerSecond));
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                string? tmp = null;
                try
                {
                    var final = ImportPlanner.Full(plan.LibraryRoot, item.DestRelPath);
                    if (!PathUtil.IsSameOrInside(final, plan.LibraryRoot))
                        throw new IOException("The destination would be outside the library folder.");
                    var dir = Path.GetDirectoryName(final)!;
                    CreateFolder(dir, plan.LibraryRoot, created);
                    tmp = Path.Combine(dir, SyncEngine.TempPrefix + Guid.NewGuid().ToString("N")[..12] + item.Decision!.OutExtension);

                    if (item.Decision.Action == FileAction.Convert)
                    {
                        if (converter == null) throw new InvalidOperationException("ffmpeg.exe is needed to convert. Install it with: winget install Gyan.FFmpeg");
                        await converter.ConvertAsync(item.Source.Path, tmp, item.Decision, ct);
                        Converter.WriteTagsFromMaster(item.Source.Path, tmp, CoverMode.KeepAsIs, 0);
                    }
                    else
                    {
                        CopyFile(item.Source.Path, tmp);
                    }

                    // Someone may have created a file with that name since planning: never overwrite, pick a free name.
                    if (File.Exists(final))
                    {
                        item.DestRelPath = ImportPlanner.Unique(item.DestRelPath, plan.LibraryRoot,
                            new HashSet<string>(StringComparer.OrdinalIgnoreCase), File.Exists);
                        final = ImportPlanner.Full(plan.LibraryRoot, item.DestRelPath);
                    }
                    File.Move(tmp, final, overwrite: false);
                    tmp = null;
                    eta.FileDone(item.EstimatedSize, new FileInfo(final).Length);
                    imported.Add(new ImportedFile(item, PathUtil.Normalize(final)));
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    eta.FileSkipped(item.EstimatedSize);
                    failed.Add((item, ex.Message));
                }
                finally
                {
                    if (tmp != null) TryDelete(tmp);
                }
            }
            progress?.Report(new ImportProgress(imported.Count + failed.Count, items.Count, null, null, 0));
            return new ImportResult(imported, failed, created, cancelled);
        }, CancellationToken.None);

    /// <summary>
    /// Originals that are safe to delete: the library copy exists, and for plain copies it's the same size as the
    /// original. Never anything inside a library folder.
    /// </summary>
    public static List<string> DeletableOriginals(ImportResult result, IReadOnlyList<string> libraryRoots) =>
        result.Imported
            .Where(f => File.Exists(f.Path) && File.Exists(f.Item.Source.Path))
            .Where(f => !libraryRoots.Any(r => PathUtil.IsSameOrInside(f.Item.Source.Path, r)))
            .Where(f => f.Item.Decision?.Action == FileAction.Convert
                ? new FileInfo(f.Path).Length > 0
                : new FileInfo(f.Path).Length == new FileInfo(f.Item.Source.Path).Length)
            .Select(f => f.Item.Source.Path)
            .ToList();

    /// <summary>
    /// After tags were cleaned up: renames the imported files (and only those) so their names match the new tags,
    /// e.g. "Unknown Artist/Track 1.flac" → "Karnivool/2026 In Verses/01 Ghost.flac". Folders the import created that
    /// end up empty are removed; a cover.jpg/folder.jpg left alone in one moves with its songs.
    /// Returns the (from, to) renames that happened.
    /// </summary>
    public static List<(string From, string To)> MatchNamesToTags(IReadOnlyList<Track> imported, string libraryRoot, IReadOnlyCollection<string> createdFolders)
    {
        var moves = new List<(string From, string To)>();
        var multiDisc = ImportPlanner.MultiDiscAlbums(imported);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in imported)
        {
            if (!File.Exists(t.Path) || !PathUtil.IsSameOrInside(t.Path, libraryRoot)) continue;
            var ext = Path.GetExtension(t.Path).ToLowerInvariant();
            var wanted = ImportPlanner.RelPathFor(t, ext, multiDisc.Contains(Core.Library.Grouping.AlbumKey(t)));
            if (PathUtil.Key(ImportPlanner.Full(libraryRoot, wanted)) == PathUtil.Key(t.Path))
            {
                taken.Add(wanted);
                continue;
            }
            // A file of this import that hasn't moved yet doesn't block the name forever, but don't overwrite it now.
            var rel = ImportPlanner.Unique(wanted, libraryRoot, taken, File.Exists);
            var to = ImportPlanner.Full(libraryRoot, rel);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(t.Path, to, overwrite: false);
                moves.Add((t.Path, PathUtil.Normalize(to)));
            }
            catch (IOException) { /* in use or vanished: keep the old name */ }
            catch (UnauthorizedAccessException) { }
        }

        // Folder art left behind in a folder the import created: follow the songs if they all went to one place.
        var created = createdFolders.Select(PathUtil.Key).ToHashSet();
        foreach (var group in moves.GroupBy(m => Path.GetDirectoryName(m.From)!, StringComparer.OrdinalIgnoreCase))
        {
            var oldDir = group.Key;
            if (!created.Contains(PathUtil.Key(oldDir)) || !Directory.Exists(oldDir)) continue;
            var newDirs = group.Select(m => Path.GetDirectoryName(m.To)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var leftovers = Directory.GetFiles(oldDir);
            if (newDirs.Count != 1 || leftovers.Length == 0 || Directory.GetDirectories(oldDir).Length > 0) continue;
            if (!leftovers.All(f => Path.GetFileName(f).ToLowerInvariant() is "cover.jpg" or "folder.jpg" or "cover.png" or "folder.png")) continue;
            foreach (var f in leftovers)
            {
                var dest = Path.Combine(newDirs[0], Path.GetFileName(f));
                if (!File.Exists(dest)) try { File.Move(f, dest); } catch (IOException) { }
            }
        }

        RemoveEmptyFolders(createdFolders);
        return moves;
    }

    /// <summary>Deletes folders from the list that are empty, deepest first. Nothing else.</summary>
    public static void RemoveEmptyFolders(IEnumerable<string> folders)
    {
        foreach (var dir in folders.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Creates a folder (and parents) inside the library, remembering each one that didn't exist yet.</summary>
    private static void CreateFolder(string dir, string root, List<string> created)
    {
        var missing = new Stack<string>();
        for (var d = dir; d != null && !Directory.Exists(d) && PathUtil.IsSameOrInside(d, root); d = Path.GetDirectoryName(d))
            missing.Push(d);
        while (missing.Count > 0)
        {
            var d = missing.Pop();
            Directory.CreateDirectory(d);
            created.Add(PathUtil.Normalize(d));
        }
    }

    private static void CopyFile(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        src.CopyTo(dst, 1 << 20);
        dst.Flush(flushToDisk: true);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* best effort */ }
    }
}
