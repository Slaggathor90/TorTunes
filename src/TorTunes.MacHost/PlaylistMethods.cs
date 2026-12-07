using System.Text.Json;
using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>Playlists: list, create, rename, delete, add songs (duplicates asked about first, wording from PlaylistRules), remove, play.</summary>
public static class PlaylistMethods
{
    public sealed record PlaylistDto(long Id, string Name, int Count);

    public static List<Track> TracksOf(LibraryService library, long id) =>
        library.Playlists.GetTracks(id, library.AllTracks.ToDictionary(t => t.Id)).ToList();

    private static List<long> Ids(JsonElement args, string name = "ids") =>
        args.TryGetProperty(name, out var e) ? e.EnumerateArray().Select(x => x.GetInt64()).ToList() : [];

    public static void Register(Bridge bridge, LibraryService library)
    {
        var repo = library.Playlists;
        repo.Changed += (_, _) => bridge.Emit("playlists.changed", new { });

        bridge.Add("playlist.list", _ => Task.FromResult<object?>(repo.GetAll().Select(p => new PlaylistDto(p.Id, p.Name, p.Count)).ToList()));

        bridge.Add("playlist.create", args =>
        {
            var name = Str(args, "name", "").Trim();
            if (name.Length == 0) throw new ArgumentException("A playlist needs a name.");
            var p = repo.Create(name, Ids(args));
            return Task.FromResult<object?>(new PlaylistDto(p.Id, p.Name, p.Count));
        });
        bridge.Add("playlist.rename", args =>
        {
            var name = Str(args, "name", "").Trim();
            if (name.Length == 0) throw new ArgumentException("A playlist needs a name.");
            repo.Rename(Int(args, "id", 0), name);
            return Task.FromResult<object?>(null);
        });
        bridge.Add("playlist.delete", args => { repo.Delete(Int(args, "id", 0)); return Task.FromResult<object?>(null); });

        // Without allowDuplicates, songs already in the playlist are not added; the answer says how many were, with the text for the question.
        bridge.Add("playlist.add", args =>
        {
            var id = Int(args, "id", 0);
            var name = repo.Get(id)?.Name ?? throw new ArgumentException("No such playlist.");
            var ids = Ids(args);
            var adding = ids.Select(i => library.AllTracks.FirstOrDefault(t => t.Id == i)).OfType<Track>().ToList();
            var (fresh, dupes) = PlaylistRules.SplitDuplicates(repo.GetTrackIds(id), adding);
            var allow = Bool(args, "allowDuplicates");
            var toAdd = allow ? adding : fresh;
            if (toAdd.Count > 0) repo.AddTracks(id, toAdd.Select(t => t.Id));
            var (title, message) = dupes.Count > 0 && !allow ? PlaylistRules.DuplicatePrompt(name, adding.Count, dupes.Count) : ("", "");
            return Task.FromResult<object?>(new { added = toAdd.Count, duplicates = allow ? 0 : dupes.Count, notice = PlaylistRules.AddedNotice(name, toAdd.Count), askTitle = title, askMessage = message });
        });

        bridge.Add("playlist.songs", args =>
        {
            var tracks = TracksOf(library, Int(args, "id", 0));
            return Task.FromResult<object?>(tracks.Select(Dto).ToList());
        });

        // Reorder: move the song at row "from" to row "to".
        bridge.Add("playlist.move", args =>
        {
            var id = Int(args, "id", 0);
            var ids = repo.GetTrackIds(id).ToList();
            int from = (int)Int(args, "from", -1), to = (int)Int(args, "to", -1);
            if (from < 0 || from >= ids.Count || to < 0 || to >= ids.Count) throw new ArgumentException("No such row.");
            var moved = ids[from]; ids.RemoveAt(from); ids.Insert(to, moved);
            repo.SetItems(id, ids);
            return Task.FromResult<object?>(null);
        });

        // M3U8 export (paths relative to the file) and import (songs matched by path, then by "folder/file name"; the rest are counted).
        bridge.Add("playlist.export", args =>
        {
            var id = Int(args, "id", 0);
            var tracks = TracksOf(library, id);
            M3u8.Save(Str(args, "path"), tracks.Select(t => (t.Path, (Track?)t)), relative: true);
            return Task.FromResult<object?>(new { songs = tracks.Count });
        });
        bridge.Add("playlist.import", args =>
        {
            var file = Str(args, "path");
            var entries = M3u8.Load(file);
            static string Tail(string path) => string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
            var byKey = library.AllTracks.GroupBy(t => PathUtil.Key(t.Path)).ToDictionary(g => g.Key, g => g.First());
            var byTail = library.AllTracks.GroupBy(t => Tail(t.Path)).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var found = new List<Track>(); var missing = 0;
            foreach (var e in entries)
            {
                Track? t = null;
                try { byKey.TryGetValue(PathUtil.Key(e.Path), out t); } catch (ArgumentException) { }
                if (t == null) byTail.TryGetValue(Tail(e.Path), out t);
                if (t != null) found.Add(t); else missing++;
            }
            var p = repo.Create(Path.GetFileNameWithoutExtension(file), found.Select(t => t.Id));
            return Task.FromResult<object?>(new { id = p.Id, name = p.Name, songs = found.Count, missing, total = entries.Count });
        });

        // Takes out the song at this position (the same song can be in a playlist twice).
        bridge.Add("playlist.removeAt", args =>
        {
            var id = Int(args, "id", 0);
            var ids = repo.GetTrackIds(id).ToList();
            var row = Int(args, "row", -1);
            if (row < 0 || row >= ids.Count) throw new ArgumentException("No such row.");
            ids.RemoveAt(row);
            repo.SetItems(id, ids);
            return Task.FromResult<object?>(null);
        });
    }
}
