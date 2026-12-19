using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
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
                Core.Breadcrumbs.Note($"import {n + 1}/{items.Count}: {item.DestRelPath}");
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
                        BackgroundWork.Run(() => Converter.WriteTagsFromMaster(item.Source.Path, tmp, CoverMode.KeepAsIs, 0));
                    }
                    else
                    {
                        BackgroundWork.Run(() => CopyFile(item.Source.Path, tmp!)); // lowest priority: playback comes first
                    }

                    // The tag clean-up goes into the copy, before it gets its name. The original is never written.
                    if (item.Changes is { IsEmpty: false } changes) BackgroundWork.Run(() => TagWriter.Apply(tmp, changes));

                    // Someone may have created a file with that name since planning: never overwrite, pick a free name.
                    if (File.Exists(final))
                    {
                        item.DestRelPath = ImportPlanner.Unique(item.DestRelPath, plan.LibraryRoot,
                            new HashSet<string>(StringComparer.OrdinalIgnoreCase), File.Exists);
                        final = ImportPlanner.Full(plan.LibraryRoot, item.DestRelPath);
                    }
                    File.Move(tmp, final, overwrite: false);
                    tmp = null;
                    if (plan.WriteFolderCover && item.Changes?.Cover is { } art) WriteFolderCover(Path.GetDirectoryName(final)!, art);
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
                : f.Item.Changes == null
                    ? new FileInfo(f.Path).Length == new FileInfo(f.Item.Source.Path).Length
                    : SameAudio(f.Item.Source, f.Path))
            .Select(f => f.Item.Source.Path)
            .ToList();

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

    /// <summary>A copy whose tags were edited: the audio itself must still match the original.</summary>
    private static bool SameAudio(Track source, string copy)
    {
        try { return source.AudioHash.Length > 0 && BackgroundWork.Run(() => AudioHasher.Compute(copy)) == source.AudioHash; }
        catch (Exception) { return false; }
    }

    /// <summary>cover.jpg next to the songs, unless the folder already has one.</summary>
    private static void WriteFolderCover(string dir, byte[] art)
    {
        var p = Path.Combine(dir, "cover.jpg");
        if (File.Exists(p)) return;
        try { File.WriteAllBytes(p, ImageTools.FitJpeg(art, 100_000, 92)); }
        catch (Exception) { /* the songs matter, the folder picture is a bonus */ }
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
