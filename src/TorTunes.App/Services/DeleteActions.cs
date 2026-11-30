using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>
/// "Delete Album…" / "Delete Song…": takes songs out of the library after a confirmation. A tick box also moves
/// the files to the Recycle Bin (so they can be restored from there); otherwise the files stay on disk and are
/// kept out of the library until restored in Settings.
/// </summary>
public static class DeleteActions
{
    /// <summary>The selection is every song of one album in the library.</summary>
    public static bool IsWholeAlbum(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return false;
        var key = Grouping.AlbumKey(tracks[0]);
        if (tracks.Any(t => Grouping.AlbumKey(t) != key)) return false;
        return App.Library.AllTracks.Count(t => Grouping.AlbumKey(t) == key) == tracks.Select(t => t.Id).Distinct().Count();
    }

    /// <summary>
    /// Deleting a whole album: from an album's own menu (<paramref name="fromAlbumMenu"/>, even a one-song album),
    /// or a song selection that happens to be every song of an album.
    /// </summary>
    private static bool AsAlbum(IReadOnlyList<Track> tracks, bool fromAlbumMenu) =>
        IsWholeAlbum(tracks) && (fromAlbumMenu || tracks.Count > 1);

    /// <summary>The menu text: "Delete Album…", "Delete Song…" or "Delete 5 Songs…".</summary>
    public static string MenuText(IReadOnlyList<Track> tracks, bool fromAlbumMenu = false) =>
        AsAlbum(tracks, fromAlbumMenu) ? "Delete Album…" : tracks.Count == 1 ? "Delete Song…" : $"Delete {tracks.Count} Songs…";

    public static async Task DeleteAsync(XamlRoot root, IReadOnlyList<Track> tracks, bool fromAlbumMenu = false)
    {
        if (tracks.Count == 0) return;
        var whole = AsAlbum(tracks, fromAlbumMenu);
        var t0 = tracks[0];
        var title = whole ? $"Delete the album “{t0.Album}”?"
            : tracks.Count == 1 ? $"Delete “{t0.DisplayTitle}”?" : $"Delete {tracks.Count} songs?";
        var songs = tracks.Count == 1 ? "The song" : $"The {tracks.Count} songs";

        var deleteFiles = new CheckBox { Content = "Also move the files to the Recycle Bin" };
        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Text = "Leave it unticked to keep the files on disk. TorTunes won't add them back when it rescans; you can restore them in Settings.",
        };
        deleteFiles.Checked += (_, _) => hint.Text = "The files can be restored from the Recycle Bin. Copies already synced to a device are removed at the next sync.";
        deleteFiles.Unchecked += (_, _) => hint.Text = "Leave it unticked to keep the files on disk. TorTunes won't add them back when it rescans; you can restore them in Settings.";
        var dlg = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 440,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = $"{songs} will be removed from your TorTunes library, playlists and play history.",
                    },
                    deleteFiles,
                    hint,
                },
            },
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        }
        catch (Exception) { return; } // another dialog is already open

        // Let go of the files first: stop the song if it's one of them and drop them from the queue.
        App.Player.Forget(tracks.Select(t => t.Id).ToHashSet());
        var paths = tracks.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        try
        {
            if (deleteFiles.IsChecked != true)
            {
                await Task.Run(() => App.Library.Scanner.RemoveFromLibrary(paths, keepOut: true));
                App.MainWindow.ShowInfo($"{Describe(tracks, whole)} deleted from the library. The files are still on disk.", "Undo",
                    () => App.Run(RestoreAsync(paths)));
                return;
            }

            var roots = App.Library.Roots.GetAll().Select(r => r.Path).ToList();
            var (gone, left) = await Task.Run(() =>
            {
                RecycleBin.Send(paths);
                var gone = paths.Where(p => !File.Exists(p)).ToList();
                foreach (var r in roots)
                    RecycleBin.RemoveEmptyFolders(gone.Where(p => PathUtil.IsSameOrInside(p, r)), r, keepTop: true);
                App.Library.Scanner.RemoveFromLibrary(gone, keepOut: false);
                return (gone, paths.Count - gone.Count);
            });
            if (left == 0)
                App.MainWindow.ShowInfo($"{Describe(tracks, whole)} deleted and moved to the Recycle Bin.");
            else
                App.MainWindow.ShowError(
                    $"{left} of {paths.Count} files couldn't be moved to the Recycle Bin (open in another program, or read-only?). Those songs were kept in the library.",
                    "Some files weren't deleted");
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            App.MainWindow.ShowError(ex.Message, "Couldn't delete");
        }
    }

    private static string Describe(IReadOnlyList<Track> tracks, bool whole) =>
        whole ? $"“{tracks[0].Album}”" : tracks.Count == 1 ? $"“{tracks[0].DisplayTitle}”" : $"{tracks.Count} songs";

    /// <summary>Lets kept files back into the library.</summary>
    public static async Task RestoreAsync(IReadOnlyList<string> paths)
    {
        App.Library.Removed.Restore(paths);
        await App.Library.RefreshFilesAsync(paths);
    }
}
