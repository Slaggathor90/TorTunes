using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>What the library pages show: search, sort and shuffle rules, the same on every interface.</summary>
public static class PageRules
{
    /// <summary>Albums with at least one song matching the search; all of them when the search is empty.</summary>
    public static List<Album> MatchingAlbums(IReadOnlyList<Album> all, string? query) =>
        string.IsNullOrWhiteSpace(query) ? all.ToList() : all.Where(a => LibraryFilter.Apply(a.Tracks, query).Any()).ToList();

    /// <summary>
    /// Genres of the songs matching the search, A to Z, or Z to A with "No genre" still last.
    /// </summary>
    public static List<Genre> GenresFor(IEnumerable<Track> allTracks, string? query, bool descending)
    {
        var tracks = string.IsNullOrWhiteSpace(query) ? allTracks : LibraryFilter.Apply(allTracks, query);
        var genres = Grouping.Genres(tracks);
        return descending
            ? genres.Where(g => g.Name != Grouping.NoGenre).Reverse().Concat(genres.Where(g => g.Name == Grouping.NoGenre)).ToList()
            : genres;
    }

    /// <summary>The Songs page order for a column header ("Title", "Time", "Album", "Genre", "Year", "Format", "Favorite"; anything else is by artist).</summary>
    public static List<Track> SortSongs(IEnumerable<Track> src, string? column, bool descending, Func<Track, bool> isFavorite)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<Track> o = column switch
        {
            "Title" => src.OrderBy(t => t.DisplayTitle, cmp),
            "Time" => src.OrderBy(t => t.DurationMs),
            "Album" => src.OrderBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
            "Genre" => src.OrderBy(t => t.Genre, cmp).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Album, cmp),
            "Year" => src.OrderBy(t => t.Year).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Album, cmp),
            "Format" => src.OrderBy(t => t.Codec).ThenBy(t => t.BitDepth).ThenBy(t => t.SampleRate),
            "Favorite" => src.OrderBy(t => isFavorite(t) ? 0 : 1).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Year)
                .ThenBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
            _ => src.OrderBy(t => t.GroupArtist, cmp).ThenBy(t => t.Year).ThenBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
        };
        var list = o.ToList();
        if (descending) list.Reverse();
        return list;
    }

    /// <summary>The songs in random order (for "Shuffle").</summary>
    public static List<Track> Shuffled(IEnumerable<Track> tracks, Random? random = null)
    {
        var r = random ?? Random.Shared;
        return tracks.OrderBy(_ => r.Next()).ToList();
    }
}
