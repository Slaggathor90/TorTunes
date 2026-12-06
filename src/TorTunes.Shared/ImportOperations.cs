using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Tags;
using TorTunes.Sync;
using TorTunes.Sync.Import;

namespace TorTunes.Shared;

/// <summary>What the import screen hands over once Import is pressed.</summary>
public sealed record ImportRequest(ImportPlan Plan, string? Ffmpeg, bool RecycleOriginals, IReadOnlyList<string> Picked);

/// <summary>Where an import's progress is shown (a card in the sidebar on Windows).</summary>
public interface IImportProgress
{
    void Start(int total, Action stop);
    void Report(ImportProgress progress);
    void Status(string text);
    void Finish(string title, string message, IReadOnlyList<string> failures);
}

/// <summary>
/// Runs an import in the background while the app stays usable: cover resizing, copying and converting,
/// adding to the library, optionally moving the originals to the trash. One import at a time.
/// </summary>
public sealed class ImportOperations(LibraryService library, TagOperations tags, ITrash trash)
{
    private CancellationTokenSource? _cts;
    private Task? _current;

    public bool IsRunning { get; private set; }

    /// <summary>Stops the running import after the file it's on and waits for that (used when the app closes).</summary>
    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_current is { } t) await t;
    }

    public Task RunAsync(ImportRequest request, IImportProgress card)
    {
        if (IsRunning) return Task.CompletedTask;
        IsRunning = true; // set here, not in the task, so a second call right behind this one is refused
        return _current = RunCoreAsync(request, card);
    }

    private async Task RunCoreAsync(ImportRequest request, IImportProgress card)
    {
        using var cts = _cts = new CancellationTokenSource();
        var plan = request.Plan;
        card.Start(plan.ToImport.Count(), cts.Cancel);
        try
        {
            var progress = new Progress<ImportProgress>(card.Report);
            await PrepareCoversAsync(plan);
            var result = await new LibraryImporter(request.Ffmpeg != null ? new Converter(request.Ffmpeg) : null).RunAsync(plan, progress, cts.Token);

            card.Status("Adding to the library…");
            // Importing a song deleted earlier (files kept) to the same place lets it back in.
            library.Removed.Restore(result.Imported.Select(f => f.Path));
            await library.RefreshFilesAsync(result.Imported.Select(f => f.Path));

            var n = result.Imported.Count;
            var message = $"{n} {(n == 1 ? "song" : "songs")} added to {plan.LibraryRoot}.";
            if (request.RecycleOriginals && n > 0)
            {
                card.Status($"Moving originals to the {trash.Name}…");
                var roots = library.Roots.GetAll().Select(r => r.Path).ToList();
                var originals = LibraryImporter.DeletableOriginals(result, roots);
                var gone = await Task.Run(() =>
                {
                    var sent = trash.Send(originals);
                    foreach (var top in request.Picked.Where(Directory.Exists)) trash.RemoveEmptyFolders(originals, top);
                    return sent;
                });
                message += gone == n ? $" Originals moved to the {trash.Name}." : $" {gone} of {n} originals moved to the {trash.Name}.";
            }
            if (result.Failed.Count > 0) message += $" {result.Failed.Count} failed.";

            var failures = result.Failed.Select(f => $"{Path.GetFileName(f.Item.Source.Path)}: {f.Error}").ToList();
            card.Finish(Title(result.Cancelled, result.Failed.Count), message, failures);
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            card.Finish("Import failed", ex.Message, []);
        }
        finally
        {
            IsRunning = false;
            _cts = null;
        }
    }

    /// <summary>The finish card's title.</summary>
    public static string Title(bool cancelled, int failed) =>
        cancelled ? "Import stopped" : failed > 0 ? "Import finished with errors" : "Import complete";

    /// <summary>Resizes new covers per the settings once, before they go into many copies.</summary>
    private Task PrepareCoversAsync(ImportPlan plan)
    {
        var options = tags.CoverOptionsFromSettings();
        return Task.Run(() =>
        {
            var prepared = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
            foreach (var c in plan.ToImport.Select(i => i.Changes).OfType<TagChanges>())
            {
                if (c.Cover == null) continue;
                if (!prepared.TryGetValue(c.Cover, out var ready))
                    prepared[c.Cover] = ready = TagEditService.PrepareCover(c.Cover, options);
                c.Cover = ready;
            }
        });
    }
}
