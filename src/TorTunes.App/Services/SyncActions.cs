using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Views;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.App.Services;

/// <summary>
/// The one-click sync on Windows: the two dialogs it may show. The steps themselves are shared
/// (<see cref="SyncOperations"/>); this keeps the call sites short.
/// </summary>
public static class SyncActions
{
    private sealed class Dialogs(XamlRoot root) : ISyncDialogs
    {
        public Task ShowNotEnoughSpaceAsync(string need) =>
            FolderActions.ShowMessageAsync(root, "Not enough space",
                $"This sync needs about {need} more than the device has free. " +
                "Untick some music, lower the conversion limits, or free up space on the device.");

        public async Task<bool> ConfirmPreviewAsync(SyncPlan plan) =>
            await new SyncPreviewDialog(plan) { XamlRoot = root }.ShowAsync() == ContentDialogResult.Primary;
    }

    public static bool SyncAllRunning => App.SyncOps.SyncAllRunning;

    public static event EventHandler SyncAllRunningChanged
    {
        add => App.SyncOps.SyncAllRunningChanged += value;
        remove => App.SyncOps.SyncAllRunningChanged -= value;
    }

    public static Task<SyncStartResult> StartAsync(XamlRoot root, Preset preset, bool batch = false) =>
        App.SyncOps.StartAsync(new Dialogs(root), preset, batch);

    public static IReadOnlyList<Preset> ConnectedPresets() => App.SyncOps.ConnectedPresets();

    public static Task SyncAllAsync(XamlRoot root) => App.SyncOps.SyncAllAsync(new Dialogs(root));
}
