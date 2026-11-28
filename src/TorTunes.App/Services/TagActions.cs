using Microsoft.UI.Xaml;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Services;

/// <summary>Runs tag edits from the UI: progress, result message with Undo, error reporting.</summary>
public static class TagActions
{
    public static CoverOptions CoverOptionsFromSettings(bool? writeFolderCover = null) => new(
        Resize: App.Settings.ResizeCoverOnEmbed,
        MaxPx: App.Settings.CoverMaxPx,
        JpegQuality: App.Settings.CoverJpegQuality,
        WriteFolderCover: writeFolderCover ?? App.Settings.WriteFolderCover);

    public static Task<bool> ApplyAsync(IReadOnlyList<Track> tracks, TagChanges changes, CoverOptions? coverOptions = null) =>
        changes.IsEmpty ? Task.FromResult(false) : ApplyEachAsync(tracks.Select(t => (t, changes)).ToList(), coverOptions);

    /// <summary>Saves a different set of changes per song (online lookup), as one undoable batch.</summary>
    public static async Task<bool> ApplyEachAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, CoverOptions? coverOptions = null)
    {
        if (edits.Count == 0) return false;
        var tracks = edits.Select(e => e.Track).ToList();
        var win = App.MainWindow;
        win.ShowBusy($"Saving {tracks.Count} {(tracks.Count == 1 ? "song" : "songs")}…");
        try
        {
            var progress = new Progress<int>(n => win.ShowBusy($"Saving {n} of {tracks.Count}…"));
            var r = await App.Library.Tags.ApplyEachAsync(edits, coverOptions ?? CoverOptionsFromSettings(), progress);
            await App.Library.ReloadAsync();
            if (r.Errors.Count > 0)
            {
                var first = r.Errors[0];
                win.ShowError($"{r.Errors.Count} could not be saved. {Path.GetFileName(first.Path)}: {first.Error}", "Some files weren't changed");
            }
            else
            {
                win.ShowInfo($"Saved {r.Saved} {(r.Saved == 1 ? "song" : "songs")}.", "Undo", () => _ = UndoAsync());
            }
            return r.Saved > 0;
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            win.ShowError(ex.Message, "Couldn't save tags");
            return false;
        }
        finally
        {
            win.HideBusy();
        }
    }

    public static async Task UndoAsync()
    {
        if (!App.Library.Tags.CanUndo) return;
        var win = App.MainWindow;
        win.ShowBusy("Undoing…");
        try
        {
            var r = await App.Library.Tags.UndoAsync();
            await App.Library.ReloadAsync();
            if (r.Errors.Count > 0) win.ShowError($"{r.Errors.Count} files could not be restored.", "Undo incomplete");
            else win.ShowInfo($"Restored {r.Saved} {(r.Saved == 1 ? "song" : "songs")}.");
        }
        finally
        {
            win.HideBusy();
        }
    }

    /// <summary>Opens Look Up Online for these songs (normally one album).</summary>
    public static async Task LookUpAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        try
        {
            await new Views.LookupDialog(tracks) { XamlRoot = root }.ShowAsync();
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Look Up Online failed");
        }
    }

    public static async Task EditAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var dlg = new Views.TagEditorDialog(tracks) { XamlRoot = root };
        if (await dlg.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
        var changes = dlg.GetChanges();
        await ApplyAsync(tracks, changes, CoverOptionsFromSettings(dlg.WriteFolderCover));
    }
}
