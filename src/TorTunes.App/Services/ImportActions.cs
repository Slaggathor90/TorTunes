using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Views;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Import;

namespace TorTunes.App.Services;

/// <summary>
/// The whole Import to Library flow: the import dialog, then (optionally) Look Up Online or the tag editor on the
/// imported songs, then renaming the files TorTunes just created so they match the cleaned-up tags.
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
            var tracks = dlg.ImportedTracks;
            if (tracks.Count == 0 || dlg.Cleanup == ImportCleanup.None) return;

            bool changed = dlg.Cleanup == ImportCleanup.LookUp
                ? await LookUpEachAlbumAsync(root, tracks)
                : await TagActions.EditAsync(root, tracks);

            if (changed && dlg.CanRename) await RenameToTagsAsync(tracks, dlg.LibraryRoot, dlg.CreatedFolders);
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

    /// <summary>Look Up Online one album at a time. Returns true if anything was saved.</summary>
    private static async Task<bool> LookUpEachAlbumAsync(XamlRoot root, IReadOnlyList<Track> tracks)
    {
        var albums = tracks.GroupBy(Grouping.AlbumKey).OrderBy(g => g.First().GroupArtist).ThenBy(g => g.First().Album).ToList();
        bool any = false;
        for (int i = 0; i < albums.Count; i++)
        {
            var dlg = new LookupDialog(albums[i].ToList()) { XamlRoot = root };
            if (albums.Count > 1) dlg.Title = $"Look Up Online: album {i + 1} of {albums.Count}";
            await dlg.ShowAsync();
            var saved = await dlg.Finished;
            any |= saved;
            if (!saved && i < albums.Count - 1)
            {
                var left = albums.Count - 1 - i;
                var next = new ContentDialog
                {
                    Title = "Look up the next album?",
                    Content = $"{left} more {(left == 1 ? "album" : "albums")} from this import to go.",
                    PrimaryButtonText = "Next album",
                    CloseButtonText = "Stop here",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = root,
                };
                if (await next.ShowAsync() != ContentDialogResult.Primary) break;
            }
        }
        return any;
    }

    /// <summary>Renames the imported files (only those) to "Artist/Year Album/01 Title" from their current tags.</summary>
    private static async Task RenameToTagsAsync(IReadOnlyList<Track> imported, string libraryRoot, IReadOnlyList<string> createdFolders)
    {
        var lib = App.Library;
        var fresh = await Task.Run(() => imported.Select(t => lib.Tracks.GetByPath(t.Path)).OfType<Track>().ToList());
        var moves = await Task.Run(() => LibraryImporter.MatchNamesToTags(fresh, libraryRoot, createdFolders));
        if (moves.Count == 0) return;
        await lib.RefreshFilesAsync(moves.SelectMany(m => new[] { m.From, m.To }));
        lib.Tags.ForgetUndo(); // the undo snapshot points at the old file names
        await lib.ReloadAsync();
        App.MainWindow.ShowInfo($"Renamed {moves.Count} {(moves.Count == 1 ? "file" : "files")} to match the new tags.");
    }
}
