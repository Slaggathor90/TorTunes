using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Controls;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>The Windows side of "go to where this song was played from": the shared rules plus scrolling the page.</summary>
public static class PlayNav
{
    /// <summary>Where to go to show <paramref name="t"/>: see <see cref="PlaySources.Destination"/>.</summary>
    public static (string Tag, object? Parameter) Destination(PlaySource? source, Track t) =>
        PlaySources.Destination(source, t, App.Favorites.IsFavorite, id => App.Library.Playlists.GetTrackIds(id));

    /// <summary>A short name for a destination ("Albums", an artist, a playlist's name).</summary>
    public static string Label(string tag, object? parameter) =>
        PlaySources.Label(tag, parameter, id => App.Library.Playlists.Get(id)?.Name);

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