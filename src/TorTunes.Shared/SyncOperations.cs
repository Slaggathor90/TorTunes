using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.Shared;

/// <summary>How a one-click sync attempt ended before (or by) starting.</summary>
public enum SyncStartKind { Started, UpToDate, NotConnected, NotEnoughSpace, Cancelled, Busy }

/// <summary>The outcome of <see cref="SyncOperations.StartAsync"/>: the fresh plan (if any) and the started session.</summary>
public sealed record SyncStartResult(SyncStartKind Kind, SyncPlan? Plan, SyncSession? Session, string Message);

/// <summary>The two questions a one-click sync may ask the user. Each interface shows them its own way.</summary>
public interface ISyncDialogs
{
    /// <summary>Tells the user the device is too full (the sync won't start).</summary>
    Task ShowNotEnoughSpaceAsync(string need);

    /// <summary>Shows what the sync will do; true if the user goes ahead.</summary>
    Task<bool> ConfirmPreviewAsync(SyncPlan plan);
}

/// <summary>
/// The one-click sync, shared by the device page's Sync button and the sidebar's sync buttons:
/// look at the device, plan, stop if up to date or out of space, show the preview if it's turned on, then start.
/// Also "Sync all devices".
/// </summary>
public sealed class SyncOperations(SyncService sync, AppSettings settings, IAppNotices notices)
{
    /// <summary>True while "Sync all devices" is working through its list.</summary>
    public bool SyncAllRunning { get; private set; }

    /// <summary>Raised on the interface thread when <see cref="SyncAllRunning"/> changes.</summary>
    public event EventHandler? SyncAllRunningChanged;

    /// <summary>
    /// Plans and starts a sync of one preset. Returns once the sync has started (it then runs in the background)
    /// or once it's clear it won't. With <paramref name="batch"/> (sync all), "up to date" and "not enough space"
    /// are returned instead of shown, so the caller can sum them up at the end.
    /// </summary>
    public async Task<SyncStartResult> StartAsync(ISyncDialogs dialogs, Preset preset, bool batch = false)
    {
        if (sync.SyncingPresetId != null)
            return new(SyncStartKind.Busy, null, null, "Another sync is running.");

        notices.ShowBusy($"Checking \"{preset.Name}\"…");
        SyncPlan? plan;
        try
        {
            var snapshot = await sync.SnapshotAsync(preset);
            plan = await sync.PlanAsync(preset, snapshot);
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            var msg = $"Couldn't read \"{preset.Name}\": {ex.Message}";
            if (!batch) notices.ShowError(msg);
            return new(SyncStartKind.NotConnected, null, null, msg);
        }
        finally { notices.HideBusy(); }

        if (plan == null)
        {
            var msg = $"\"{preset.Name}\" isn't connected.";
            if (!batch) notices.ShowError(msg);
            return new(SyncStartKind.NotConnected, null, null, msg);
        }
        if (!plan.HasChanges)
        {
            var msg = $"\"{preset.Name}\" is already up to date.";
            if (!batch) notices.ShowInfo(msg);
            return new(SyncStartKind.UpToDate, plan, null, msg);
        }
        if (!plan.Fits)
        {
            var need = Format.Bytes(-plan.ProjectedFree + SyncPlan.Margin);
            if (!batch) await dialogs.ShowNotEnoughSpaceAsync(need);
            return new(SyncStartKind.NotEnoughSpace, plan, null, $"\"{preset.Name}\" needs about {need} more space.");
        }
        if (settings.SyncPreview && !await dialogs.ConfirmPreviewAsync(plan))
            return new(SyncStartKind.Cancelled, plan, null, $"Skipped \"{preset.Name}\".");
        // The device page or another button may have started a sync while we were planning.
        if (sync.SyncingPresetId != null)
            return new(SyncStartKind.Busy, plan, null, "Another sync is running.");
        return new(SyncStartKind.Started, plan, sync.Start(plan), "");
    }

    /// <summary>Waits until a started sync has finished (completed, stopped or failed).</summary>
    public Task WhenFinishedAsync(SyncSession session)
    {
        if (!session.IsRunning) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        void OnFinished(object? sender, SyncSession s)
        {
            if (!ReferenceEquals(s, session)) return;
            sync.SyncFinished -= OnFinished;
            tcs.TrySetResult();
        }
        sync.SyncFinished += OnFinished;
        return tcs.Task;
    }

    /// <summary>Connected presets, in sidebar order: what "Sync all devices" will sync.</summary>
    public IReadOnlyList<Preset> ConnectedPresets() => sync.Presets.Where(sync.IsConnected).ToList();

    /// <summary>Syncs every connected preset one after another, each with its own settings, then sums it up.</summary>
    public async Task SyncAllAsync(ISyncDialogs dialogs)
    {
        if (SyncAllRunning || sync.SyncingPresetId != null) return;
        var presets = ConnectedPresets();
        if (presets.Count == 0) return;
        SetSyncAllRunning(true);
        int synced = 0, upToDate = 0;
        bool stopped = false;
        var problems = new List<string>();
        try
        {
            foreach (var p in presets)
            {
                // Re-check: it may have been removed or unplugged since we started.
                var preset = sync.Store.GetPreset(p.Id);
                if (preset == null || !sync.IsConnected(preset)) continue;
                var start = await StartAsync(dialogs, preset, batch: true);
                switch (start.Kind)
                {
                    case SyncStartKind.Started:
                        await WhenFinishedAsync(start.Session!);
                        var s = start.Session!;
                        if (s.Result is { Cancelled: true }) { stopped = true; break; }
                        if (s.Result is null) problems.Add($"\"{preset.Name}\" failed");
                        else if (s.Result.Failed > 0) problems.Add($"\"{preset.Name}\": {s.Result.Failed} files failed");
                        else synced++;
                        break;
                    case SyncStartKind.UpToDate: upToDate++; break;
                    case SyncStartKind.Cancelled: break;
                    default: problems.Add(start.Message); break;
                }
                if (stopped) break; // Stop on one device means stop the whole run
            }
        }
        finally { SetSyncAllRunning(false); }

        var summary = Summary(synced, upToDate);
        if (stopped) notices.ShowInfo(("Sync all stopped. " + summary).Trim());
        else if (problems.Count > 0) notices.ShowError(string.Join(" · ", problems) + (summary.Length > 0 ? " " + summary : ""), "Sync all finished with problems");
        else notices.ShowInfo("Sync all: " + (summary.Length > 0 ? summary : "nothing to do."));
    }

    /// <summary>"Synced 2 devices, 1 already up to date." (empty when both are zero).</summary>
    public static string Summary(int synced, int upToDate)
    {
        var parts = new List<string>();
        if (synced > 0) parts.Add($"synced {synced} device{(synced == 1 ? "" : "s")}");
        if (upToDate > 0) parts.Add($"{upToDate} already up to date");
        return parts.Count == 0 ? "" : char.ToUpper(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
    }

    private void SetSyncAllRunning(bool value)
    {
        SyncAllRunning = value;
        SyncAllRunningChanged?.Invoke(this, EventArgs.Empty);
    }
}
