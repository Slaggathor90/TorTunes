using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>
/// The rules and wording of "Delete Album…" / "Delete Song…". Wording that mentions the trash takes its name
/// ("Recycle Bin" or "Trash") from <see cref="ITrash.Name"/>.
/// </summary>
public static class DeleteRules
{
    /// <summary>The selection is every song of one album in the library.</summary>
    public static bool IsWholeAlbum(IReadOnlyList<Track> tracks, IReadOnlyList<Track> library)
    {
        if (tracks.Count == 0) return false;
        var key = Grouping.AlbumKey(tracks[0]);
        if (tracks.Any(t => Grouping.AlbumKey(t) != key)) return false;
        return library.Count(t => Grouping.AlbumKey(t) == key) == tracks.Select(t => t.Id).Distinct().Count();
    }

    /// <summary>
    /// Deleting a whole album: from an album's own menu (<paramref name="fromAlbumMenu"/>, even a one-song album),
    /// or a song selection that happens to be every song of an album.
    /// </summary>
    public static bool AsAlbum(IReadOnlyList<Track> tracks, IReadOnlyList<Track> library, bool fromAlbumMenu) =>
        IsWholeAlbum(tracks, library) && (fromAlbumMenu || tracks.Count > 1);

    /// <summary>The menu text: "Delete Album…", "Delete Song…" or "Delete 5 Songs…".</summary>
    public static string MenuText(IReadOnlyList<Track> tracks, IReadOnlyList<Track> library, bool fromAlbumMenu = false) =>
        AsAlbum(tracks, library, fromAlbumMenu) ? "Delete Album…" : tracks.Count == 1 ? "Delete Song…" : $"Delete {tracks.Count} Songs…";

    public static string Title(IReadOnlyList<Track> tracks, bool whole) =>
        whole ? $"Delete the album “{tracks[0].Album}”?"
            : tracks.Count == 1 ? $"Delete “{tracks[0].DisplayTitle}”?" : $"Delete {tracks.Count} songs?";

    public static string Message(int count) =>
        $"{(count == 1 ? "The song" : $"The {count} songs")} will be removed from your TorTunes library, playlists and play history.";

    public static string TickBoxText(string trashName) => $"Also move the files to the {trashName}";

    /// <summary>The hint under the tick box, for each state of it.</summary>
    public static string Hint(bool moveFiles, string trashName) => moveFiles
        ? $"The files can be restored from the {trashName}. Copies already synced to a device are removed at the next sync."
        : "Leave it unticked to keep the files on disk. TorTunes won't add them back when it rescans; you can restore them in Settings.";

    public static string Describe(IReadOnlyList<Track> tracks, bool whole) =>
        whole ? $"“{tracks[0].Album}”" : tracks.Count == 1 ? $"“{tracks[0].DisplayTitle}”" : $"{tracks.Count} songs";
}

/// <summary>Deleting songs after the user has confirmed: out of the library, optionally the files to the trash.</summary>
public sealed class DeleteOperations(LibraryService library, PlayerService player, IAppNotices notices, ITrash trash)
{
    public ITrash Trash => trash;

    public bool IsWholeAlbum(IReadOnlyList<Track> tracks) => DeleteRules.IsWholeAlbum(tracks, library.AllTracks);

    public bool AsAlbum(IReadOnlyList<Track> tracks, bool fromAlbumMenu) => DeleteRules.AsAlbum(tracks, library.AllTracks, fromAlbumMenu);

    public string MenuText(IReadOnlyList<Track> tracks, bool fromAlbumMenu = false) => DeleteRules.MenuText(tracks, library.AllTracks, fromAlbumMenu);

    /// <summary>
    /// Deletes <paramref name="tracks"/>. Without <paramref name="moveFilesToTrash"/> the files stay on disk and are kept
    /// out of the library until restored in Settings.
    /// </summary>
    public async Task DeleteAsync(IReadOnlyList<Track> tracks, bool whole, bool moveFilesToTrash)
    {
        if (tracks.Count == 0) return;
        // Let go of the files first: stop the song if it's one of them and drop them from the queue.
        player.Forget(tracks.Select(t => t.Id).ToHashSet());
        var paths = tracks.Select(t => t.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        try
        {
            if (!moveFilesToTrash)
            {
                await Task.Run(() => library.Scanner.RemoveFromLibrary(paths, keepOut: true));
                notices.ShowInfo($"{DeleteRules.Describe(tracks, whole)} deleted from the library. The files are still on disk.", "Undo",
                    () => _ = RestoreSafeAsync(paths));
                return;
            }

            var roots = library.Roots.GetAll().Select(r => r.Path).ToList();
            var (gone, left) = await Task.Run(() =>
            {
                trash.Send(paths);
                var gone = paths.Where(p => !File.Exists(p)).ToList();
                foreach (var r in roots)
                    trash.RemoveEmptyFolders(gone.Where(p => PathUtil.IsSameOrInside(p, r)), r, keepTop: true);
                library.Scanner.RemoveFromLibrary(gone, keepOut: false);
                return (gone, paths.Count - gone.Count);
            });
            if (left == 0)
                notices.ShowInfo($"{DeleteRules.Describe(tracks, whole)} deleted and moved to the {trash.Name}.");
            else
                notices.ShowError(
                    $"{left} of {paths.Count} files couldn't be moved to the {trash.Name} (open in another program, or read-only?). Those songs were kept in the library.",
                    "Some files weren't deleted");
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            notices.ShowError(ex.Message, "Couldn't delete");
        }
    }

    /// <summary>Lets kept files back into the library.</summary>
    public async Task RestoreAsync(IReadOnlyList<string> paths)
    {
        library.Removed.Restore(paths);
        await library.RefreshFilesAsync(paths);
    }

    private async Task RestoreSafeAsync(IReadOnlyList<string> paths)
    {
        try { await RestoreAsync(paths); }
        catch (Exception ex) { ErrorLog.Log(ex); }
    }
}
