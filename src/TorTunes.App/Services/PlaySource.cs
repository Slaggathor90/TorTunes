using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Controls;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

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
    public static (string Tag, object? Parameter) Destination(PlaySource? source, Track t)
    {
        var albums = ("albums", (object?)Grouping.AlbumKey(t));
        if (source == null) return albums;
        var tag = source.Tag;
        switch (tag)
        {
            case "albums": return albums;
            case "recent" or "played" or "mostplayed": return (tag, null);
            case "songs": return (tag, t.Id);
            case "favorites": return App.Favorites.IsFavorite(t) ? (tag, null) : albums;
            case "artists" when source.Detail is { } artist:
                return Grouping.Artists(Grouping.Albums([t])).Any(a => Same(a.Name, artist)) ? (tag, artist) : albums;
            case "genres" when source.Detail is { } genre:
                return Grouping.Genres([t]).Any(g => Same(g.Name, genre)) ? (tag, genre) : albums;
        }
        if (tag.StartsWith("playlist:") && long.TryParse(tag["playlist:".Length..], out var id)
            && App.Library.Playlists.GetTrackIds(id).Contains(t.Id))
            return (tag, id);
        return albums;
    }

    /// <summary>A short name for a destination, e.g. "Albums", "Massive Attack", "Recently Played", a playlist's name.</summary>
    public static string Label(string tag, object? parameter) => tag switch
    {
        "albums" => "Albums",
        "recent" => "Recently Added",
        "played" => "Recently Played",
        "mostplayed" => "Most Played",
        "favorites" => "Favorites",
        "songs" => "Songs",
        "artists" or "genres" => parameter as string ?? (tag == "artists" ? "Artists" : "Genres"),
        _ when parameter is long id => App.Library.Playlists.Get(id)?.Name ?? "a playlist",
        _ => "Albums",
    };

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Scrolls the album with this key to the top of its scroll area, once <paramref name="root"/> is on screen.
    /// For pages that show albums one under another (Artists, Genres, Recently Added).
    /// </summary>
    public static void BringAlbumIntoView(FrameworkElement root, string albumKey)
    {
        void Go()
        {
            var detail = Find(root, albumKey);
            detail?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
        }
        if (root.IsLoaded)
        {
            root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Go);
            return;
        }
        RoutedEventHandler? onLoaded = null;
        onLoaded = (_, _) =>
        {
            root.Loaded -= onLoaded;
            root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Go);
        };
        root.Loaded += onLoaded;
    }

    private static AlbumDetail? Find(DependencyObject d, string key)
    {
        if (d is AlbumDetail { Album: { } a } detail && a.Key == key) return detail;
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
            if (Find(VisualTreeHelper.GetChild(d, i), key) is { } found) return found;
        return null;
    }
}
