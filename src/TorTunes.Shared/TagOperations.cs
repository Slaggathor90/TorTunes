using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.Shared;

/// <summary>
/// Saving tag edits and undoing them: progress, the result message with Undo, error reporting. The editors
/// (dialogs, windows) belong to each interface; they hand their changes to this.
/// </summary>
public sealed class TagOperations(LibraryService library, AppSettings settings, IAppNotices notices)
{
    public CoverOptions CoverOptionsFromSettings(bool? writeFolderCover = null) => new(
        Resize: settings.ResizeCoverOnEmbed,
        MaxPx: settings.CoverMaxPx,
        JpegQuality: settings.CoverJpegQuality,
        WriteFolderCover: writeFolderCover ?? settings.WriteFolderCover);

    /// <summary>Cover Art Archive size to download: 1200 px is plenty when covers get resized anyway, else the original.</summary>
    public int CoverDownloadSize => settings.ResizeCoverOnEmbed && settings.CoverMaxPx <= 1200 ? 1200 : 0;

    public Task<bool> ApplyAsync(IReadOnlyList<Track> tracks, TagChanges changes, CoverOptions? coverOptions = null) =>
        changes.IsEmpty ? Task.FromResult(false) : ApplyEachAsync(tracks.Select(t => (t, changes)).ToList(), coverOptions);

    /// <summary>Saves a different set of changes per song (online lookup), as one undoable batch.</summary>
    public async Task<bool> ApplyEachAsync(IReadOnlyList<(Track Track, TagChanges Changes)> edits, CoverOptions? coverOptions = null)
    {
        if (edits.Count == 0) return false;
        var tracks = edits.Select(e => e.Track).ToList();
        notices.ShowBusy($"Saving {tracks.Count} {(tracks.Count == 1 ? "song" : "songs")}…");
        try
        {
            var progress = new Progress<int>(n => notices.ShowBusy($"Saving {n} of {tracks.Count}…"));
            var r = await library.Tags.ApplyEachAsync(edits, coverOptions ?? CoverOptionsFromSettings(), progress);
            await library.ReloadAsync();
            if (r.Errors.Count > 0)
            {
                var first = r.Errors[0];
                notices.ShowError($"{r.Errors.Count} could not be saved. {Path.GetFileName(first.Path)}: {first.Error}", "Some files weren't changed");
            }
            else
            {
                notices.ShowInfo($"Saved {r.Saved} {(r.Saved == 1 ? "song" : "songs")}.", "Undo", () => _ = UndoAsync());
            }
            return r.Saved > 0;
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            notices.ShowError(ex.Message, "Couldn't save tags");
            return false;
        }
        finally
        {
            notices.HideBusy();
        }
    }

    public async Task UndoAsync()
    {
        if (!library.Tags.CanUndo) return;
        notices.ShowBusy("Undoing…");
        try
        {
            var r = await library.Tags.UndoAsync();
            await library.ReloadAsync();
            if (r.Errors.Count > 0) notices.ShowError($"{r.Errors.Count} files could not be restored.", "Undo incomplete");
            else notices.ShowInfo($"Restored {r.Saved} {(r.Saved == 1 ? "song" : "songs")}.");
        }
        finally
        {
            notices.HideBusy();
        }
    }

    /// <summary>"Move Featured Artists to Title": fixes every given song in one undoable step.</summary>
    public async Task MoveFeaturedAsync(IReadOnlyList<Track> tracks)
    {
        var edits = WithFeaturedMoved(tracks);
        if (edits.Count == 0) return;
        await ApplyEachAsync(edits);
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

    /// <summary>
    /// After an artist edit that changes the name: the name the artist will be listed under (the album artist of most
    /// songs, else the artist), or null if the name doesn't change.
    /// </summary>
    public static string? RenamedArtist(IReadOnlyList<Track> tracks, TagChanges changes)
    {
        if (tracks.Count == 0 || (changes.Artist == null && changes.AlbumArtist == null)) return null;
        var name = tracks.Select(t => changes.ApplyTo(t).GroupArtist).GroupBy(n => n)
            .OrderByDescending(g => g.Count()).First().Key;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
