using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>
/// Where playback was started: the sidebar page (its tag, e.g. "artists", "played", "playlist:5") and, for pages
/// with a list on the left, what was picked there (the artist or genre name).
/// </summary>
public sealed record PlaySource(string Tag, string? Detail);

/// <summary>A page that knows more about where you are on it than its sidebar tag (e.g. the artist you picked).</summary>
public interface IPlaySourcePage
{
    string? PlaySourceDetail { get; }
}

/// <summary>A song to scroll to and select once a page has opened ("go to the playing song").</summary>
public sealed record PendingReveal(long TrackId, string AlbumKey);

public static class PlaySources
{
    /// <summary>
    /// Where to go to show <paramref name="t"/>: the page it was played from if the song is still there,
    /// otherwise its album in Albums. Returns the sidebar tag and the page's usual parameter.
    /// </summary>
    public static (string Tag, object? Parameter) Destination(
        PlaySource? source, Track t, Func<Track, bool> isFavorite, Func<long, IReadOnlyList<long>> playlistTrackIds)
    {
        var albums = ("albums", (object?)Grouping.AlbumKey(t));
        if (source == null) return albums;
        var tag = source.Tag;
        switch (tag)
        {
            case "albums": return albums;
            case "recent" or "played" or "mostplayed": return (tag, null);
            case "songs": return (tag, t.Id);
            case "favorites": return isFavorite(t) ? (tag, null) : albums;
            case "artists" when source.Detail is { } artist:
                return Grouping.Artists(Grouping.Albums([t])).Any(a => Same(a.Name, artist)) ? (tag, artist) : albums;
            case "genres" when source.Detail is { } genre:
                return Grouping.Genres([t]).Any(g => Same(g.Name, genre)) ? (tag, genre) : albums;
        }
        if (tag.StartsWith("playlist:") && long.TryParse(tag["playlist:".Length..], out var id)
            && playlistTrackIds(id).Contains(t.Id))
            return (tag, id);
        return albums;
    }

    /// <summary>A short name for a destination, e.g. "Albums", "Massive Attack", "Recently Played", a playlist's name.</summary>
    public static string Label(string tag, object? parameter, Func<long, string?> playlistName) => tag switch
    {
        "albums" => "Albums",
        "recent" => "Recently Added",
        "played" => "Recently Played",
        "mostplayed" => "Most Played",
        "favorites" => "Favorites",
        "songs" => "Songs",
        "artists" or "genres" => parameter as string ?? (tag == "artists" ? "Artists" : "Genres"),
        _ when parameter is long id => playlistName(id) ?? "a playlist",
        _ => "Albums",
    };

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);
}
