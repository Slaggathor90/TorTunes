using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Tags;
using TorTunes.Sync;
using TorTunes.Sync.Import;

namespace TorTunes.App.Services;

/// <summary>What the import dialog hands over once Import is pressed.</summary>
public sealed record ImportRequest(ImportPlan Plan, string? Ffmpeg, bool RecycleOriginals, IReadOnlyList<string> Picked);

/// <summary>
/// Runs an import in the background while the app stays usable. Progress shows in the sidebar card
/// (<see cref="Controls.ImportProgressCard"/>), which also has the Stop button. One import at a time.
/// </summary>
public static class ImportRunner
{
    private static CancellationTokenSource? _cts;
    private static Task? _current;

    public static bool IsRunning { get; private set; }

    /// <summary>Stops the running import after the file it's on and waits for that (used when the app closes).</summary>
    public static async Task StopAsync()
    {
        _cts?.Cancel();
        if (_current is { } t) await t;
    }

    public static Task RunAsync(ImportRequest request)
    {
        if (IsRunning) return Task.CompletedTask;
        return _current = RunCoreAsync(request);
    }

    private static async Task RunCoreAsync(ImportRequest request)
    {
        IsRunning = true;
        var card = App.MainWindow.ImportCard;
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
            App.Library.Removed.Restore(result.Imported.Select(f => f.Path));
            await App.Library.RefreshFilesAsync(result.Imported.Select(f => f.Path));

            var n = result.Imported.Count;
            var message = $"{n} {(n == 1 ? "song" : "songs")} added to {plan.LibraryRoot}.";
            if (request.RecycleOriginals && n > 0)
            {
                card.Status("Moving originals to the Recycle Bin…");
                var roots = App.Library.Roots.GetAll().Select(r => r.Path).ToList();
                var originals = LibraryImporter.DeletableOriginals(result, roots);
                var gone = await Task.Run(() =>
                {
                    var sent = RecycleBin.Send(originals);
                    foreach (var top in request.Picked.Where(Directory.Exists)) RecycleBin.RemoveEmptyFolders(originals, top);
                    return sent;
                });
                message += gone == n ? " Originals moved to the Recycle Bin." : $" {gone} of {n} originals moved to the Recycle Bin.";
            }
            if (result.Failed.Count > 0) message += $" {result.Failed.Count} failed.";

            var failures = result.Failed.Select(f => $"{Path.GetFileName(f.Item.Source.Path)}: {f.Error}").ToList();
            var title = result.Cancelled ? "Import stopped" : result.Failed.Count > 0 ? "Import finished with errors" : "Import complete";
            card.Finish(title, message, failures);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            card.Finish("Import failed", ex.Message, []);
        }
        finally
        {
            IsRunning = false;
            _cts = null;
        }
    }

    /// <summary>Resizes new covers per the settings once, before they go into many copies.</summary>
    private static Task PrepareCoversAsync(ImportPlan plan)
    {
        var options = TagActions.CoverOptionsFromSettings();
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
