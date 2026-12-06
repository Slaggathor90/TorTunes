using Microsoft.UI.Xaml;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Services;

/// <summary>Runs tag edits from the UI: progress, result message with Undo, error reporting.</summary>
public static class TagActions
{
    public static CoverOptions CoverOptionsFromSettings(bool? writeFolderCover = null) => App.Tags.CoverOptionsFromSettings(writeFolderCover);

    public static int CoverDownloadSize => App.Tags.CoverDownloadSize;

    public static Task<bool> ApplyAsync(IReadOnlyList<Track> tracks, TagChanges changes, CoverOptions? coverOptions = null) =>
        App.Tags.ApplyAsync(tracks, changes, coverOptions);

    public static Task<bool> ApplyEachAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, CoverOptions? coverOptions = null) =>
        App.Tags.ApplyEachAsync(edits, coverOptions);

    public static Task UndoAsync() => App.Tags.UndoAsync();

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
        if (TagOperations.RenamedArtist(tracks, changes) is { } name) renamed?.Invoke(name);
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

    public static List<(Track Track, TagChanges Changes)> WithFeaturedMoved(IReadOnlyList<Track> tracks, TagChanges? shared = null) =>
        TagOperations.WithFeaturedMoved(tracks, shared);

    /// <summary>Right-click "Move Featured Artists to Title": fixes every selected song in one undoable step.</summary>
    public static Task MoveFeaturedAsync(IReadOnlyList<Track> tracks) => App.Tags.MoveFeaturedAsync(tracks);
}
