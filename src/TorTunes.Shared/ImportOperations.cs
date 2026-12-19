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

    /// <summary>How many more imports are waiting behind the running one (0 when none).</summary>
    void Queued(int count) { }
}

/// <summary>
/// Runs an import in the background while the app stays usable: cover resizing, copying and converting,
/// adding to the library, optionally moving the originals to the trash. One import at a time.
/// </summary>
public sealed class ImportOperations(LibraryService library, TagOperations tags, ITrash trash)
{
    private CancellationTokenSource? _cts;
    private Task? _current;
    private readonly object _gate = new();
    private readonly Queue<(ImportRequest Request, IImportProgress Card, TaskCompletionSource Done)> _queue = new();
    private readonly List<(string Title, string Message, IReadOnlyList<string> Failures)> _finished = []; // earlier imports of this batch

    public bool IsRunning { get; private set; }

    /// <summary>Stops the running import after the file it's on, drops the ones waiting, and waits (used when the app closes).</summary>
    public async Task StopAsync()
    {
        CancelQueue();
        _cts?.Cancel();
        if (_current is { } t) await t;
    }

    private void CancelQueue()
    {
        lock (_gate)
            while (_queue.Count > 0) _queue.Dequeue().Done.TrySetResult();
    }

    /// <summary>Runs the import now, or queues it behind the one running. The task ends when this import is done.</summary>
    public Task RunAsync(ImportRequest request, IImportProgress card)
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _queue.Enqueue((request, card, done));
                card.Queued(_queue.Count);
                return done.Task;
            }
            IsRunning = true; // set here, not in the task, so a second call right behind this one is queued
            return _current = DrainAsync(request, card);
        }
    }

    private async Task DrainAsync(ImportRequest request, IImportProgress card)
    {
        var next = (Request: request, Card: card, Done: (TaskCompletionSource?)null);
        try
        {
            while (true)
            {
                try { await RunCoreAsync(next.Request, next.Card); }
                finally { next.Done?.TrySetResult(); }
                lock (_gate)
                {
                    if (_queue.Count == 0) return;
                    var q = _queue.Dequeue();
                    next = (q.Request, q.Card, q.Done);
                }
            }
        }
        finally
        {
            lock (_gate) IsRunning = false;
        }
    }

    /// <summary>Reports an import's result. With more waiting it's kept, and shown together with the last one's.</summary>
    private void Finish(IImportProgress card, string title, string message, IReadOnlyList<string> failures)
    {
        Core.Breadcrumbs.Note($"import ended: {title}");
        List<(string Title, string Message, IReadOnlyList<string> Failures)>? all = null;
        lock (_gate)
        {
            if (_queue.Count > 0) { _finished.Add((title, message, failures)); return; }
            if (_finished.Count > 0) { all = [.. _finished, (title, message, failures)]; _finished.Clear(); }
        }
        if (all == null) { card.Finish(title, message, failures); return; }
        var worst = all.Any(f => f.Title == "Import failed") ? "Import failed"
            : all.Any(f => f.Title == "Import stopped") ? "Import stopped"
            : all.Any(f => f.Title == "Import finished with errors") ? "Import finished with errors" : "Import complete";
        card.Finish(worst, string.Join(" ", all.Select(f => f.Message)), all.SelectMany(f => f.Failures).ToList());
    }

    private async Task RunCoreAsync(ImportRequest request, IImportProgress card)
    {
        using var cts = _cts = new CancellationTokenSource();
        var plan = request.Plan;
        Core.Breadcrumbs.Note($"import starts: {plan.ToImport.Count()} songs into {plan.LibraryRoot}");
        card.Start(plan.ToImport.Count(), () => { CancelQueue(); cts.Cancel(); });
        lock (_gate) card.Queued(_queue.Count);
        try
        {
            var progress = new Progress<ImportProgress>(card.Report);
            await PrepareCoversAsync(plan);
            var result = await new LibraryImporter(request.Ffmpeg != null ? new Converter(request.Ffmpeg) : null).RunAsync(plan, progress, cts.Token);

            Core.Breadcrumbs.Note($"import: copying done ({result.Imported.Count} ok, {result.Failed.Count} failed), adding to the library");
            card.Status("Adding to the library…");
            // Importing a song deleted earlier (files kept) to the same place lets it back in.
            library.Removed.Restore(result.Imported.Select(f => f.Path));
            await library.RefreshFilesAsync(result.Imported.Select(f => f.Path));

            var n = result.Imported.Count;
            var message = $"{n} {(n == 1 ? "song" : "songs")} added to {plan.LibraryRoot}.";
            if (request.RecycleOriginals && n > 0)
            {
                Core.Breadcrumbs.Note("import: moving originals to the recycle bin");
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
            Finish(card, Title(result.Cancelled, result.Failed.Count), message, failures);
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            Finish(card, "Import failed", ex.Message, []);
        }
        finally
        {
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
        return Task.Run(() => BackgroundWork.Run(() =>
        {
            var prepared = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
            foreach (var c in plan.ToImport.Select(i => i.Changes).OfType<TagChanges>())
            {
                if (c.Cover == null) continue;
                if (!prepared.TryGetValue(c.Cover, out var ready))
                    prepared[c.Cover] = ready = TagEditService.PrepareCover(c.Cover, options);
                c.Cover = ready;
            }
        }));
    }
}
