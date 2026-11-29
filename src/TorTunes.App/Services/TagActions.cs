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

    /// <summary>Cover Art Archive size to download: 1200 px is plenty when covers get resized anyway, else the original.</summary>
    public static int CoverDownloadSize => App.Settings.ResizeCoverOnEmbed && App.Settings.CoverMaxPx <= 1200 ? 1200 : 0;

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

    /// <summary>Right-click "Find Cover Art": pick a cover found online and write only the artwork.</summary>
    public static async Task FindCoverAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        try
        {
            var dlg = new Views.CoverSearchDialog(tracks) { XamlRoot = root };
            await dlg.ShowAsync();
            if (dlg.Cover is { } cover)
                await ApplyAsync(tracks, new TagChanges { Cover = cover }, CoverOptionsFromSettings(dlg.WriteFolderCover));
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Find Cover Art failed");
        }
    }

    /// <summary>Opens the tag editor and saves what it returns. True if anything was saved.</summary>
    public static async Task<bool> EditAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return false;
        var dlg = new Views.TagEditorDialog(tracks) { XamlRoot = root };
        if (await dlg.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return false;
        var changes = dlg.GetChanges();
        var options = CoverOptionsFromSettings(dlg.WriteFolderCover);
        return dlg.MoveFeatured
            ? await ApplyEachAsync(WithFeaturedMoved(tracks, changes), options)
            : await ApplyAsync(tracks, changes, options);
    }

    /// <summary>
    /// Edit Artist Tags: artist, album artist, genre, composer and comment for every song by the artist.
    /// <paramref name="renamed"/> is told the artist's new name first, so the page can stay on the artist after a rename.
    /// </summary>
    public static async Task<bool> EditArtistAsync(XamlRoot root, string artist, IReadOnlyList<Track> tracks, Action<string>? renamed = null)
    {
        if (tracks.Count == 0) return false;
        var dlg = new Views.TagEditorDialog(tracks, artist, artistFields: true) { XamlRoot = root };
        if (await dlg.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return false;
        var changes = dlg.GetChanges();
        if (changes.Artist != null || changes.AlbumArtist != null)
        {
            // The name the page lists the artist under: the album artist of most songs, else the artist.
            var name = tracks.Select(t => changes.ApplyTo(t).GroupArtist).GroupBy(n => n)
                .OrderByDescending(g => g.Count()).First().Key;
            if (!string.IsNullOrWhiteSpace(name)) renamed?.Invoke(name);
        }
        return dlg.MoveFeatured
            ? await ApplyEachAsync(WithFeaturedMoved(tracks, changes))
            : await ApplyAsync(tracks, changes);
    }

    /// <summary>
    /// Edit Album Tags: the album-by-album editor from Import, for library albums, saved as one undoable batch.
    /// Only one dialog can be open at a time, so the dialog hides for Look Up Online (which only collects the edits
    /// here) and is shown again with the results.
    /// </summary>
    public static async Task<bool> EditAlbumsAsync(XamlRoot root, string title, IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return false;
        try
        {
            var dlg = new Views.AlbumTagsDialog(tracks, title) { XamlRoot = root };
            while (true)
            {
                await dlg.ShowAsync();
                if (dlg.PendingLookup is not { Count: > 0 } pending) break;
                var lookup = new Views.LookupDialog(pending) { XamlRoot = root, CollectOnly = true };
                await lookup.ShowAsync();
                await lookup.Finished;
                dlg.UseLookup(lookup.Collected, lookup.CollectedFolderCover);
            }
            if (!dlg.Saved) return false;
            return await ApplyEachAsync(dlg.Edits(), CoverOptionsFromSettings(dlg.WriteFolderCover));
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Couldn't edit album tags");
            return false;
        }
    }

    /// <summary>
    /// Per-song changes: the shared edits plus, for each song whose artist says "feat. X", the artist cut to the main
    /// artist and "(feat. X)" added to the title. Songs left with nothing to change are skipped.
    /// </summary>
    public static List<(Track Track, TagChanges Changes)> WithFeaturedMoved(IReadOnlyList<Track> tracks, TagChanges? shared = null)
    {
        var list = new List<(Track, TagChanges)>();
        foreach (var t in tracks)
        {
            var c = shared?.Clone() ?? new TagChanges();
            var artist = c.Artist ?? t.Artist;
            var title = c.Title ?? t.Title;
            var (a, ti) = Featuring.MoveToTitle(artist, title);
            if (a != artist) c.Artist = a;
            if (ti != title) c.Title = ti;
            if (!c.IsEmpty) list.Add((t, c));
        }
        return list;
    }

    /// <summary>Right-click "Move Featured Artists to Title": fixes every selected song in one undoable step.</summary>
    public static async Task MoveFeaturedAsync(IReadOnlyList<Track> tracks)
    {
        var edits = WithFeaturedMoved(tracks);
        if (edits.Count == 0) return;
        await ApplyEachAsync(edits);
    }
}
