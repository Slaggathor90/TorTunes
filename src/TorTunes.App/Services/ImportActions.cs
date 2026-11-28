using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Views;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Services;

/// <summary>
/// The whole Import to Library flow. When copying with a tag clean-up: the import dialog, then Look Up Online or the
/// tag editor in "collect" mode (nothing is written to the originals), then the import dialog again, which writes the
/// edits into the copies so they're named and filed by the cleaned-up tags. When adding a folder, the clean-up
/// happens afterwards on the files in that folder.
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
            await dlg.ShowAsync();

            if (dlg.CleanupBeforeCopy != ImportCleanup.None)
            {
                var tracks = dlg.TracksToImport;
                var (edits, folderCover) = dlg.CleanupBeforeCopy == ImportCleanup.LookUp
                    ? await LookUpEachAlbumAsync(root, tracks, collect: true)
                    : await CollectFromTagEditorAsync(root, tracks);
                await PrepareCoversAsync(edits);
                dlg.UseEdits(edits, folderCover);
                await dlg.ShowAsync();
            }

            if (dlg.CleanupAfterAdd != ImportCleanup.None && dlg.AddedTracks.Count > 0)
            {
                if (dlg.CleanupAfterAdd == ImportCleanup.LookUp) await LookUpEachAlbumAsync(root, dlg.AddedTracks, collect: false);
                else await TagActions.EditAsync(root, dlg.AddedTracks);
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

    /// <summary>The tag editor on the songs to import, returning its edits per song without writing them.</summary>
    private static async Task<(List<(Track, TagChanges)>, bool)> CollectFromTagEditorAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        var dlg = new TagEditorDialog(tracks) { XamlRoot = root };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return ([], false);
        var changes = dlg.GetChanges();
        var edits = dlg.MoveFeatured
            ? TagActions.WithFeaturedMoved(tracks, changes)
            : tracks.Select(t => (t, changes)).ToList();
        return (edits, dlg.WriteFolderCover);
    }

    /// <summary>
    /// Look Up Online one album at a time. With <paramref name="collect"/> nothing is written: the edits are returned
    /// for the import to put into the copies. Without it (an added folder) each album is saved as usual.
    /// </summary>
    private static async Task<(List<(Track, TagChanges)>, bool)> LookUpEachAlbumAsync(XamlRoot root, IReadOnlyList<Track> tracks, bool collect)
    {
        var albums = tracks.GroupBy(Grouping.AlbumKey).OrderBy(g => g.First().GroupArtist).ThenBy(g => g.First().Album).ToList();
        var edits = new List<(Track, TagChanges)>();
        bool folderCover = false;
        for (int i = 0; i < albums.Count; i++)
        {
            var dlg = new LookupDialog(albums[i].ToList()) { XamlRoot = root, CollectOnly = collect };
            if (albums.Count > 1) dlg.Title = $"Look Up Online: album {i + 1} of {albums.Count}";
            await dlg.ShowAsync();
            var saved = await dlg.Finished;
            edits.AddRange(dlg.Collected);
            folderCover |= dlg.CollectedFolderCover;
            if (!saved && i < albums.Count - 1)
            {
                var left = albums.Count - 1 - i;
                var next = new ContentDialog
                {
                    Title = "Look up the next album?",
                    Content = $"{left} more {(left == 1 ? "album" : "albums")} from this import to go." +
                              (collect ? " Albums you skip are imported with their tags as they are." : ""),
                    PrimaryButtonText = "Next album",
                    CloseButtonText = collect ? "Import the rest as they are" : "Stop here",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = root,
                };
                if (await next.ShowAsync() != ContentDialogResult.Primary) break;
            }
        }
        return (edits, folderCover);
    }

    /// <summary>Resizes new covers per the settings once, before they go into many copies.</summary>
    private static Task PrepareCoversAsync(List<(Track, TagChanges)> edits)
    {
        var options = TagActions.CoverOptionsFromSettings();
        return Task.Run(() =>
        {
            var prepared = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
            foreach (var (_, c) in edits.DistinctBy(e => e.Item2, ReferenceEqualityComparer.Instance))
            {
                if (c.Cover == null) continue;
                if (!prepared.TryGetValue(c.Cover, out var ready))
                    prepared[c.Cover] = ready = TagEditService.PrepareCover(c.Cover, options);
                c.Cover = ready;
            }
        });
    }
}
