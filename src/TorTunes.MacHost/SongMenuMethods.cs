using System.Diagnostics;
using System.Text.Json;
using TorTunes.Core.Models;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>What the right-click menu of songs and the album "…" menu do beyond playing: reveal in Finder, move featured artists, delete.</summary>
public static class SongMenuMethods
{
    public static List<Track> Chosen(LibraryService library, JsonElement args)
    {
        var order = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToList();
        var byId = library.AllTracks.ToDictionary(t => t.Id);
        return order.Where(byId.ContainsKey).Select(i => byId[i]).ToList();
    }

    public static void Register(Bridge bridge, LibraryService library, TagOperations tags, DeleteOperations deletes)
    {
        // The delete confirmation's text for these songs (shared wording: DeleteRules), so the sheet says what Windows says.
        bridge.Add("menu.deleteInfo", args =>
        {
            var songs = Chosen(library, args);
            if (songs.Count == 0) throw new ArgumentException("Nothing chosen.");
            var fromAlbum = Bool(args, "fromAlbum");
            var whole = deletes.AsAlbum(songs, fromAlbum);
            var trash = deletes.Trash.Name;
            return Task.FromResult<object?>(new
            {
                title = DeleteRules.Title(songs, whole), message = DeleteRules.Message(songs.Count), tickBox = DeleteRules.TickBoxText(trash),
                hintOff = DeleteRules.Hint(false, trash), hintOn = DeleteRules.Hint(true, trash), menuText = deletes.MenuText(songs, fromAlbum),
            });
        });

        bridge.Add("songs.delete", async args =>
        {
            var songs = Chosen(library, args);
            await deletes.DeleteAsync(songs, deletes.AsAlbum(songs, Bool(args, "fromAlbum")), Bool(args, "moveFiles"));
            return null;
        });

        bridge.Add("songs.moveFeatured", async args => { await tags.MoveFeaturedAsync(Chosen(library, args)); return null; });

        // Selects the file in Finder.
        bridge.Add("songs.reveal", args =>
        {
            var first = Chosen(library, args).FirstOrDefault() ?? throw new ArgumentException("Nothing chosen.");
            using var p = Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-R", first.Path }, UseShellExecute = false })!;
            return Task.FromResult<object?>(null);
        });
    }
}
