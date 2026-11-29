using Microsoft.UI.Xaml;
using TorTunes.App.Views;

namespace TorTunes.App.Services;

/// <summary>
/// The whole Import to Library flow. The import dialog does everything itself except Look Up Online, which is its own
/// dialog: only one dialog can be open at a time, so the import dialog hides, Look Up Online runs in "collect" mode
/// (nothing is written to the source files), and the import dialog is shown again with the results on its Tags step.
/// Once Import is pressed the dialog closes and the copying runs in the background (<see cref="ImportRunner"/>).
/// </summary>
public static class ImportActions
{
    private static bool _running;

    public static async Task RunAsync(XamlRoot root)
    {
        if (_running) return;
        _running = true;
        try
        {
            var dlg = new ImportDialog { XamlRoot = root };
            while (true)
            {
                await dlg.ShowAsync();
                if (dlg.PendingLookup is not { Count: > 0 } tracks) break;

                var lookup = new LookupDialog(tracks) { XamlRoot = root, CollectOnly = true };
                await lookup.ShowAsync();
                await lookup.Finished;
                dlg.UseLookup(lookup.Collected, lookup.CollectedFolderCover);
            }
            if (dlg.Request is { } request)
            {
                _running = false; // the dialog is closed: another import can be set up while this one runs
                await ImportRunner.RunAsync(request);
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Import failed");
        }
        finally
        {
            _running = false;
        }
    }
}
