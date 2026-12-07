using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>The choices the pages remember (stored by the shared <see cref="AppSettings"/>, the same names Windows uses).</summary>
public static class SettingsMethods
{
    private static readonly string[] SortPages = ["albums", "artists", "genres"];

    public static void Register(Bridge bridge, LibraryService library)
    {
        var settings = new AppSettings(library.Db);

        bridge.Add("ui.get", _ => Task.FromResult<object?>(new
        {
            tileSize = settings.AlbumTileSize, minTileSize = AppSettings.MinTileSize, maxTileSize = AppSettings.MaxTileSize,
            albumsView = settings.AlbumsView, favoritesView = settings.FavoritesView,
            sortDescending = SortPages.ToDictionary(p => p, settings.SortDescending),
        }));

        // Any of: tileSize, albumsView ("grid", "list", "gallery"), or sortPage + descending.
        bridge.Add("ui.set", args =>
        {
            if (args.TryGetProperty("tileSize", out _)) settings.AlbumTileSize = Int(args, "tileSize", AppSettings.DefaultTileSize);
            if (Str(args, "albumsView", "") is "grid" or "list" or "gallery") settings.AlbumsView = Str(args, "albumsView");
            if (Str(args, "favoritesView", "") is "songs" or "albums" or "artists") settings.FavoritesView = Str(args, "favoritesView");
            if (Str(args, "sortPage", "") is { Length: > 0 } page && SortPages.Contains(page)) settings.SetSortDescending(page, Bool(args, "descending"));
            return Task.FromResult<object?>(null);
        });
    }
}
