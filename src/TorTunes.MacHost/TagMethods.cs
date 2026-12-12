using System.Text.Json;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Shared;
using TorTunes.Core.Audio;

namespace TorTunes.MacHost;

/// <summary>
/// Messages from the shared operations (saved, errors, undo) go to the app as "notice" events. A message with an Undo action
/// keeps it, and <c>notice.undo</c> runs it: the same button undoes a tag edit or a delete that kept the files.
/// </summary>
public sealed class MacNotices(Bridge bridge) : IAppNotices
{
    private Action? _undo;

    public void ShowInfo(string message, string? actionText = null, Action? action = null)
    {
        _undo = actionText == "Undo" ? action : null;
        bridge.Emit("notice", new { kind = "info", message, title = (string?)null, canUndo = _undo != null });
    }
    public void ShowError(string message, string? title = null) { _undo = null; bridge.Emit("notice", new { kind = "error", message, title }); }
    public void ShowBusy(string message) => bridge.Emit("notice", new { kind = "busy", message, title = (string?)null });
    public void HideBusy() => bridge.Emit("notice", new { kind = "idle", message = "", title = (string?)null });

    public void RunUndo() { var u = _undo; _undo = null; u?.Invoke(); }
}

/// <summary>The tag editor: what the chosen songs say (a field that differs shows as multiple), and saving edits into the files.</summary>
public static class TagMethods
{
    public sealed record Field(string? Value, bool Multiple);

    private static readonly (string Name, Func<Track, string> Get)[] Fields =
    [
        ("title", t => t.Title), ("artist", t => t.Artist), ("albumArtist", t => t.AlbumArtist), ("album", t => t.Album),
        ("year", t => t.Year > 0 ? t.Year.ToString() : ""), ("genre", t => t.Genre),
        ("trackNo", t => t.TrackNo > 0 ? t.TrackNo.ToString() : ""), ("trackTotal", t => t.TrackTotal > 0 ? t.TrackTotal.ToString() : ""),
        ("discNo", t => t.DiscNo > 0 ? t.DiscNo.ToString() : ""), ("discTotal", t => t.DiscTotal > 0 ? t.DiscTotal.ToString() : ""),
        ("composer", t => t.Composer), ("comment", t => t.Comment),
    ];

    private static List<Track> Chosen(LibraryService library, JsonElement args)
    {
        var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToHashSet();
        return LookupMethods.Pool(library, args).Where(t => ids.Contains(t.Id)).ToList();
    }

    public static void Register(Bridge bridge, LibraryService library, TagOperations tags, MacNotices notices)
    {
        bridge.Add("notice.undo", _ => { notices.RunUndo(); return Task.FromResult<object?>(null); });
        bridge.Add("tags.get", args => Task.FromResult<object?>(Get(Chosen(library, args))));

        // changes: only the fields to write; "" or 0 clears a field. coverPath: a picture file to embed; removeCover: take the art out.
        bridge.Add("tags.apply", async args =>
        {
            var songs = Chosen(library, args);
            var changes = ReadChanges(args.GetProperty("changes"));
            if (args.TryGetProperty("coverPath", out var cp) && cp.GetString() is { Length: > 0 } path) changes.Cover = await File.ReadAllBytesAsync(path);
            bool? folderCover = args.TryGetProperty("folderCover", out var fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False ? fc.ValueKind == JsonValueKind.True : null;
            var saved = await tags.ApplyAsync(songs, changes, tags.CoverOptionsFromSettings(folderCover));
            return new { saved, canUndo = library.Tags.CanUndo };
        });

        // Edit Album Tags: the songs grouped into albums, then every album's edits saved as one undoable batch.
        bridge.Add("tags.albums", args => Task.FromResult<object?>(Chosen(library, args)
            .GroupBy(TorTunes.Core.Library.Grouping.AlbumKey)
            .Select(g => new { key = g.Key, title = g.First().Album, artist = g.First().AlbumArtist.Length > 0 ? g.First().AlbumArtist : g.First().Artist,
                               year = g.First().Year, ids = g.OrderBy(t => t.DiscNo).ThenBy(t => t.TrackNo).Select(t => t.Id).ToList() })
            .OrderBy(a => a.artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.year).ThenBy(a => a.title, StringComparer.CurrentCultureIgnoreCase).ToList()));

        bridge.Add("tags.applyEach", async args =>
        {
            var all = library.AllTracks.ToDictionary(t => t.Id);
            var edits = new List<(Track Track, TagChanges Changes)>();
            foreach (var album in args.GetProperty("albums").EnumerateArray())
            {
                var changes = ReadChanges(album.GetProperty("changes"));
                if (album.TryGetProperty("coverPath", out var cp) && cp.GetString() is { Length: > 0 } path) changes.Cover = await File.ReadAllBytesAsync(path);
                if (changes.IsEmpty) continue;
                foreach (var id in album.GetProperty("ids").EnumerateArray())
                    if (all.TryGetValue(id.GetInt64(), out var t)) edits.Add((t, changes));
            }
            bool? folderCover = args.TryGetProperty("folderCover", out var fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False ? fc.ValueKind == JsonValueKind.True : null;
            edits = MergeLookups(edits, args, ref folderCover);
            var saved = edits.Count > 0 && await tags.ApplyEachAsync(edits, tags.CoverOptionsFromSettings(folderCover));
            return new { saved, canUndo = library.Tags.CanUndo };
        });
        bridge.Add("tags.undo", async _ => { await tags.UndoAsync(); return new { canUndo = library.Tags.CanUndo }; });
    }

    /// <summary>
    /// Folds what Look Up Online collected ("lookups": tokens) into the album edits: per song, the found tags first and the fields typed
    /// in the editor on top, so what the person sees in the form is what is written. Used tokens are dropped.
    /// </summary>
    public static List<(Track Track, TagChanges Changes)> MergeLookups(List<(Track Track, TagChanges Changes)> edits, JsonElement args, ref bool? folderCover)
    {
        if (!args.TryGetProperty("lookups", out var tokens)) return edits;
        var byId = new Dictionary<long, (Track Track, TagChanges Changes)>();
        lock (LookupMethods.Collected)
            foreach (var token in tokens.EnumerateArray().Select(t => t.GetString() ?? ""))
            {
                if (!LookupMethods.Collected.Remove(token, out var got)) continue;
                foreach (var (t, c) in got.Edits) byId[t.Id] = byId.TryGetValue(t.Id, out var old) ? (t, old.Changes.MergedWith(c)) : (t, c);
                if (got.FolderCover == true) folderCover = true;
            }
        foreach (var (t, c) in edits) byId[t.Id] = byId.TryGetValue(t.Id, out var old) ? (t, old.Changes.MergedWith(c)) : (t, c);
        return byId.Values.ToList();
    }

    public static object Get(IReadOnlyList<Track> songs)
    {
        var fields = Fields.ToDictionary(f => f.Name, f =>
        {
            var values = songs.Select(f.Get).Distinct().ToList();
            return values.Count == 1 ? new Field(values[0], false) : new Field(null, values.Count > 1);
        });
        var keys = songs.Select(TorTunes.Core.Library.Grouping.AlbumKey).Distinct().ToList();
        return new { count = songs.Count, fields, hasCover = songs.Any(t => t.HasCover), albumKey = keys.Count == 1 ? keys[0] : null, paths = songs.Take(3).Select(t => t.Path).ToList() };
    }

    public static TagChanges ReadChanges(JsonElement e)
    {
        string? S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? I(string n) => S(n) is not { } s ? null
            : s.Trim().Length == 0 ? 0 // empty clears the number
            : int.TryParse(s, out var i) && i >= 0 ? i : throw new ArgumentException($"\"{s}\" is not a number for {n}.");
        return new TagChanges
        {
            Title = S("title"), Artist = S("artist"), AlbumArtist = S("albumArtist"), Album = S("album"), Year = I("year"), Genre = S("genre"),
            TrackNo = I("trackNo"), TrackTotal = I("trackTotal"), DiscNo = I("discNo"), DiscTotal = I("discTotal"),
            Composer = S("composer"), Comment = S("comment"),
            RemoveCover = e.TryGetProperty("removeCover", out var r) && r.ValueKind == JsonValueKind.True,
        };
    }
}
