using System.ComponentModel;
using System.Text.Json;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>Playback for the app. The engine's PlayerService does the work; this only translates (BRIDGE.md).</summary>
public static class PlayerMethods
{
    public sealed record TrackDto(long Id, string Title, string Artist, string Album, string AlbumKey, int Year, string Format, bool Favorite, string From, string FromPage, string FromParam);
    public sealed record StateDto(bool Playing, double Position, double Duration, TrackDto? Track, bool Shuffle, string Repeat, float Volume);

    public static void Register(Bridge bridge, HostDispatcher ui, PlayerService? player, LibraryService library,
        LibraryMethods.AlbumIndex albums, LibraryMethods.SongIndex songs, string? unavailable)
    {
        // The engine's playback code expects the interface thread, as on Windows, so commands go through it.
        Task<object?> OnUi(Func<object?> work)
        {
            var done = new TaskCompletionSource<object?>();
            if (!ui.TryEnqueue(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } }))
                done.SetException(new InvalidOperationException("The engine is shutting down."));
            return done.Task;
        }

        Task<object?> Do(Func<PlayerService, object?> work) =>
            player == null ? throw new InvalidOperationException(unavailable ?? "Playback isn't available.") : OnUi(() => work(player));

        if (player != null)
        {
            player.Volume = new AppSettings(library.Db).Volume;
            player.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayerService.LastError) && player.LastError is { } error) bridge.Emit("player.error", new { message = error });
                else bridge.Emit("player.state", State(player, library));
            };
        }

        // The app says which page it is on, so "Playing from" can name it.
        PlaySource? source = null;
        if (player != null) player.SourceProvider = () => source;
        bridge.Add("player.setSource", args => { source = new PlaySource(Str(args, "tag"), Str(args, "detail", "") is { Length: > 0 } d ? d : null); return Task.FromResult<object?>(null); });

        // Up Next (Windows: the queue button): what comes after the playing song, in order.
        if (player != null) player.UpNext.CollectionChanged += (_, _) => bridge.Emit("queue.changed", new { });
        bridge.Add("queue.get", _ => Do(p => p.UpNext.Select(t => new { t.Id, Title = t.DisplayTitle, Artist = t.GroupArtist ?? "" }).ToList()));
        bridge.Add("queue.play", args => Do(p => { if (p.UpNext.FirstOrDefault(t => t.Id == Int(args, "id", 0)) is { } t) p.PlayUpNextItem(t); return null; }));
        bridge.Add("queue.remove", args => Do(p => { if (p.UpNext.FirstOrDefault(t => t.Id == Int(args, "id", 0)) is { } t) p.RemoveFromUpNext(t); return null; }));
        bridge.Add("queue.clear", _ => Do(p => { p.ClearUpNext(); return null; }));
        bridge.Add("queue.move", args => Do(p =>
        {
            int from = Int(args, "from", -1), to = Int(args, "to", -1);
            if (from < 0 || to < 0 || from >= p.UpNext.Count || to >= p.UpNext.Count || from == to) return null;
            p.UpNext.Move(from, to);
            p.CommitUpNextOrder();
            return null;
        }));

        bridge.Add("player.state", _ => Do(p => State(p, library)));

        // "Play the list I'm looking at, from this row": the same search and sort as library.songs.
        bridge.Add("player.playSongs", args => Do(p =>
        {
            var list = songs.Get(Str(args, "query", ""), Str(args, "sort", ""), Bool(args, "descending"));
            if (list.Count == 0) return null;
            p.PlayTracks(list, Math.Clamp(Int(args, "row", 0), 0, list.Count - 1));
            return null;
        }));

        bridge.Add("player.playAlbum", args => Do(p =>
        {
            var key = Str(args, "albumKey");
            var album = albums.Get().FirstOrDefault(a => a.Key == key) ?? throw new ArgumentException("No such album.");
            var tracks = Bool(args, "shuffle") ? PageRules.Shuffled(album.Tracks) : album.Tracks.ToList();
            p.PlayTracks(tracks, Math.Clamp(Int(args, "index", 0), 0, tracks.Count - 1));
            return null;
        }));

        // Plays these songs (by id) in this order, from this row: for Favorites, Recently Played and Most Played.
        bridge.Add("player.playIds", args => Do(p =>
        {
            var byId = library.AllTracks.ToDictionary(t => t.Id);
            var tracks = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).Where(byId.ContainsKey).Select(i => byId[i]).ToList();
            if (tracks.Count == 0) return null;
            p.PlayTracks(tracks, Math.Clamp(Int(args, "row", 0), 0, tracks.Count - 1));
            return null;
        }));

        bridge.Add("player.playNext", args => Do(p => { p.PlayNext(SongMenuMethods.Chosen(library, args)); return null; }));
        bridge.Add("player.addToQueue", args => Do(p => { p.AddToQueue(SongMenuMethods.Chosen(library, args)); return null; }));

        bridge.Add("player.playPlaylist", args => Do(p =>
        {
            var tracks = PlaylistMethods.TracksOf(library, Int(args, "id", 0));
            if (tracks.Count == 0) return null;
            p.PlayTracks(Bool(args, "shuffle") ? PageRules.Shuffled(tracks) : tracks, Math.Clamp(Int(args, "row", 0), 0, tracks.Count - 1));
            return null;
        }));

        bridge.Add("player.playPause", _ => Do(p => { p.PlayPauseCommand.Execute(null); return null; }));
        bridge.Add("player.next", _ => Do(p => { p.NextCommand.Execute(null); return null; }));
        bridge.Add("player.previous", _ => Do(p => { p.PreviousCommand.Execute(null); return null; }));
        bridge.Add("player.toggleShuffle", _ => Do(p => { p.ToggleShuffleCommand.Execute(null); return null; }));
        bridge.Add("player.cycleRepeat", _ => Do(p => { p.CycleRepeatCommand.Execute(null); return null; }));
        bridge.Add("player.seek", args => Do(p => { p.SeekTo(Math.Max(0, Dbl(args, "seconds"))); return null; }));
        bridge.Add("player.volume", args => Do(p =>
        {
            p.Volume = (float)Math.Clamp(Dbl(args, "value"), 0, 1);
            new AppSettings(library.Db).Volume = p.Volume;
            return null;
        }));
    }

    /// <summary>"Playing from …": the page the list was started from, as on Windows (shared PlaySources).</summary>
    private static string From(PlayerService p, Track t, LibraryService library)
    {
        var (tag, parameter) = PlaySources.Destination(p.Source, t, IsFavorite, id => library.Playlists.GetTrackIds(id));
        return PlaySources.Label(tag, parameter is long or string ? parameter : null, id => library.Playlists.Get(id)?.Name);
    }

    /// <summary>The page behind "Playing from …" in the app's own names ("pl:3" for a playlist), and its parameter (artist, genre or album key).</summary>
    private static (string Page, string Param) FromPage(PlayerService p, Track t, LibraryService library)
    {
        var (tag, parameter) = PlaySources.Destination(p.Source, t, IsFavorite, id => library.Playlists.GetTrackIds(id));
        return parameter is long id && tag.StartsWith("playlist:") ? ("pl:" + id, "") : (tag, parameter as string ?? "");
    }

    internal static StateDto State(PlayerService p, LibraryService library) => new(
        p.IsPlaying, p.Position, p.Duration,
        p.CurrentTrack is { } t ? new TrackDto(t.Id, t.DisplayTitle, t.Artist, t.Album, Grouping.AlbumKey(t), t.Year, t.FormatLabel, IsFavorite(t), From(p, t, library), FromPage(p, t, library).Page, FromPage(p, t, library).Param) : null,
        p.IsShuffle, p.Repeat.ToString().ToLowerInvariant(), p.Volume);

    private static double Dbl(JsonElement args, string name) =>
        args.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : throw new ArgumentException($"Missing {name}.");
}
