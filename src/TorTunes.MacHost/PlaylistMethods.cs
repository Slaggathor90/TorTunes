using System.Text.Json;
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
            return Task.FromResult<object?>(tracks.Select(t => new SongDto(t.Id, t.DisplayTitle, t.Artist, t.Album, t.Genre, t.Year, t.DurationMs, t.TrackNo, Track.QualitySummary([t]))).ToList());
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
