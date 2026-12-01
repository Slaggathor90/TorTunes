using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Views;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.App.Services;

/// <summary>How a one-click sync attempt ended before (or by) starting.</summary>
public enum SyncStartKind { Started, UpToDate, NotConnected, NotEnoughSpace, Cancelled, Busy }

/// <summary>The outcome of <see cref="SyncActions.StartAsync"/>: the fresh plan (if any) and the started session.</summary>
public sealed record SyncStartResult(SyncStartKind Kind, SyncPlan? Plan, SyncSession? Session, string Message);

/// <summary>
/// The one-click sync, shared by the device page's Sync button and the sidebar's sync buttons:
/// look at the device, plan, stop if up to date or out of space, show the preview if it's turned on, then start.
/// </summary>
public static class SyncActions
{
    /// <summary>True while "Sync all devices" is working through its list.</summary>
    public static bool SyncAllRunning { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="SyncAllRunning"/> changes.</summary>
    public static event EventHandler? SyncAllRunningChanged;

    /// <summary>
    /// Plans and starts a sync of one preset. Returns once the sync has started (it then runs in the background)
    /// or once it's clear it won't. With <paramref name="batch"/> (sync all), "up to date" and "not enough space"
    /// are returned instead of shown, so the caller can sum them up at the end.
    /// </summary>
    public static async Task<SyncStartResult> StartAsync(XamlRoot root, Preset preset, bool batch = false)
    {
        var win = App.MainWindow;
        if (App.Sync.SyncingPresetId != null)
            return new(SyncStartKind.Busy, null, null, "Another sync is running.");

        win.ShowBusy($"Checking \"{preset.Name}\"…");
        SyncPlan? plan;
        try
        {
            var snapshot = await App.Sync.SnapshotAsync(preset);
            plan = await App.Sync.PlanAsync(preset, snapshot);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            win.HideBusy();
            var msg = $"Couldn't read \"{preset.Name}\": {ex.Message}";
            if (!batch) win.ShowError(msg);
            return new(SyncStartKind.NotConnected, null, null, msg);
        }
        finally { win.HideBusy(); }

        if (plan == null)
        {
            var msg = $"\"{preset.Name}\" isn't connected.";
            if (!batch) win.ShowError(msg);
            return new(SyncStartKind.NotConnected, null, null, msg);
        }
        if (!plan.HasChanges)
        {
            var msg = $"\"{preset.Name}\" is already up to date.";
            if (!batch) win.ShowInfo(msg);
            return new(SyncStartKind.UpToDate, plan, null, msg);
        }
        if (!plan.Fits)
        {
            var need = Format.Bytes(-plan.ProjectedFree + SyncPlan.Margin);
            if (!batch)
                await FolderActions.ShowMessageAsync(root, "Not enough space",
                    $"This sync needs about {need} more than the device has free. " +
                    "Untick some music, lower the conversion limits, or free up space on the device.");
            return new(SyncStartKind.NotEnoughSpace, plan, null, $"\"{preset.Name}\" needs about {need} more space.");
        }
        if (App.Settings.SyncPreview)
        {
            var dlg = new SyncPreviewDialog(plan) { XamlRoot = root };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary)
                return new(SyncStartKind.Cancelled, plan, null, $"Skipped \"{preset.Name}\".");
        }
        // The device page or another button may have started a sync while we were planning.
        if (App.Sync.SyncingPresetId != null)
            return new(SyncStartKind.Busy, plan, null, "Another sync is running.");
        return new(SyncStartKind.Started, plan, App.Sync.Start(plan), "");
    }

    /// <summary>Waits until a started sync has finished (completed, stopped or failed).</summary>
    public static Task WhenFinishedAsync(SyncSession session)
    {
        if (!session.IsRunning) return Task.CompletedTask;
        var tcs = new TaskCompletionSource();
        void OnFinished(object? sender, SyncSession s)
        {
            if (!ReferenceEquals(s, session)) return;
            App.Sync.SyncFinished -= OnFinished;
            tcs.TrySetResult();
        }
        App.Sync.SyncFinished += OnFinished;
        return tcs.Task;
    }

    /// <summary>Connected presets, in sidebar order: what "Sync all devices" will sync.</summary>
    public static IReadOnlyList<Preset> ConnectedPresets() => App.Sync.Presets.Where(App.Sync.IsConnected).ToList();

    /// <summary>Syncs every connected preset one after another, each with its own settings, then sums it up.</summary>
    public static async Task SyncAllAsync(XamlRoot root)
    {
        if (SyncAllRunning || App.Sync.SyncingPresetId != null) return;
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
                var preset = App.Sync.Store.GetPreset(p.Id);
                if (preset == null || !App.Sync.IsConnected(preset)) continue;
                var start = await StartAsync(root, preset, batch: true);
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

        var parts = new List<string>();
        if (synced > 0) parts.Add($"synced {synced} device{(synced == 1 ? "" : "s")}");
        if (upToDate > 0) parts.Add($"{upToDate} already up to date");
        var summary = parts.Count == 0 ? "" : char.ToUpper(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
        if (stopped) App.MainWindow.ShowInfo(("Sync all stopped. " + summary).Trim());
        else if (problems.Count > 0) App.MainWindow.ShowError(string.Join(" · ", problems) + (summary.Length > 0 ? " " + summary : ""), "Sync all finished with problems");
        else App.MainWindow.ShowInfo("Sync all: " + (summary.Length > 0 ? summary : "nothing to do."));
    }

    private static void SetSyncAllRunning(bool value)
    {
        SyncAllRunning = value;
        SyncAllRunningChanged?.Invoke(null, EventArgs.Empty);
    }
}
