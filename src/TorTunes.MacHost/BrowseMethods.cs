using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>Hearts and the pages built from them or from history: Favorites, Recently Played, Most Played, Recently Added.</summary>
public static class BrowseMethods
{
    public sealed record PlayedDto(SongDto Song, int Plays);
    public sealed record SectionDto(string Title, IReadOnlyList<AlbumDto> Albums);

    public static void Register(Bridge bridge, LibraryService library, FavoritesService favorites, AlbumIndex albums)
    {
        // Hearts a set of songs on or off (ids are song ids). Hearts live only in the database, never in tags.
        bridge.Add("favorites.set", args =>
        {
            var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToHashSet();
            var uids = library.AllTracks.Where(t => ids.Contains(t.Id)).Select(t => t.Uid).Where(u => u.Length > 0).ToList();
            favorites.Set(FavoriteType.Track, uids, Bool(args, "favorite"));
            return Task.FromResult<object?>(null);
        });

        bridge.Add("favorites.setAlbum", args =>
        {
            var key = Str(args, "albumKey");
            var uid = albums.Get().FirstOrDefault(a => a.Key == key)?.Tracks[0].AlbumUid ?? "";
            if (uid.Length > 0) favorites.Set(FavoriteType.Album, [uid], Bool(args, "favorite"));
            return Task.FromResult<object?>(null);
        });

        bridge.Add("favorites.setArtist", args =>
        {
            var name = Str(args, "name");
            var uid = Grouping.Artists(albums.Get()).FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.CurrentCultureIgnoreCase))?.Albums[0].Tracks[0].ArtistUid ?? "";
            if (uid.Length > 0) favorites.Set(FavoriteType.Artist, [uid], Bool(args, "favorite"));
            return Task.FromResult<object?>(null);
        });

        // Hearted albums and artists for the Favorites page (matching the search).
        bridge.Add("favorites.albums", args =>
        {
            var found = PageRules.MatchingAlbums(albums.Get(), Str(args, "query", "")).Where(IsAlbumFavorite).ToList();
            return Task.FromResult<object?>(found.Select(a => new AlbumDto(a.Key, a.Title, a.Artist, a.Year, a.Tracks.Count, a.DurationMs, a.Tracks.Any(t => t.HasCover))).ToList());
        });
        bridge.Add("favorites.artists", args =>
        {
            var found = Grouping.Artists(PageRules.MatchingAlbums(albums.Get(), Str(args, "query", ""))).Where(IsArtistFavorite).ToList();
            return Task.FromResult<object?>(found.Select(a => new GroupDto(a.Name, a.Albums.Count, a.TrackCount, true, a.Albums.SelectMany(x => x.Tracks).Select(t => t.Id).ToList())).ToList());
        });
        // The ids of an artist's songs (album order), to play or shuffle.
        bridge.Add("artist.songs", args =>
        {
            var a = Grouping.Artists(albums.Get()).FirstOrDefault(x => string.Equals(x.Name, Str(args, "name"), StringComparison.CurrentCultureIgnoreCase));
            return Task.FromResult<object?>(a?.Albums.SelectMany(x => x.Tracks).Select(t => t.Id).ToList() ?? []);
        });

        // Hearted songs, matching the search, newest hearts are not tracked so by artist/album order.
        bridge.Add("favorites.songs", args =>
        {
            var found = LibraryFilter.Apply(library.AllTracks.Where(favorites.IsFavorite), Str(args, "query", ""));
            return Task.FromResult<object?>(PageRules.SortSongs(found, "", false, _ => true).Select(Dto).ToList());
        });

        // kind: "played" (most recently started first) or "most" (most counted plays first).
        bridge.Add("history.songs", args =>
        {
            var stats = Str(args, "kind", "played") == "most" ? library.History.MostPlayed() : library.History.RecentlyPlayed();
            var byId = library.AllTracks.ToDictionary(t => t.Id);
            var query = Str(args, "query", "");
            var rows = stats.Where(s => byId.ContainsKey(s.TrackId)).Select(s => (Track: byId[s.TrackId], s.Plays))
                .Where(r => string.IsNullOrWhiteSpace(query) || LibraryFilter.Apply([r.Track], query).Any())
                .Select(r => new PlayedDto(Dto(r.Track), r.Plays)).ToList();
            return Task.FromResult<object?>(rows);
        });

        bridge.Add("library.recent", args =>
        {
            var matching = PageRules.MatchingAlbums(albums.Get(), Str(args, "query", ""));
            var sections = Grouping.RecentlyAdded(matching, DateTime.Now, 50)
                .Select(s => new SectionDto(s.Title, s.Albums.Select(a => new AlbumDto(a.Key, a.Title, a.Artist, a.Year, a.Tracks.Count, a.DurationMs, a.Tracks.Any(t => t.HasCover))).ToList())).ToList();
            return Task.FromResult<object?>(sections);
        });
    }
}
