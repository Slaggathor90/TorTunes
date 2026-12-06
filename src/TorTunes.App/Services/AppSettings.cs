using System.Globalization;
using TorTunes.Core.Data;
using TorTunes.Playback;

namespace TorTunes.App.Services;

/// <summary>User preferences, stored in the library DB's settings table.</summary>
public sealed class AppSettings(LibraryDb db)
{
    public float Volume
    {
        get => float.TryParse(db.GetSetting("volume"), CultureInfo.InvariantCulture, out var v) ? v : 0.8f;
        set => db.SetSetting("volume", value.ToString(CultureInfo.InvariantCulture));
    }

    public OutputMode OutputMode
    {
        get => db.GetSetting("output_mode") == "exclusive" ? OutputMode.Exclusive : OutputMode.Shared;
        set => db.SetSetting("output_mode", value == OutputMode.Exclusive ? "exclusive" : "shared");
    }

    /// <summary>Exclusive mode: WASAPI device index, -1 = default device.</summary>
    public int WasapiDevice
    {
        get => int.TryParse(db.GetSetting("wasapi_device"), out var v) ? v : -1;
        set => db.SetSetting("wasapi_device", value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Tag editor: also write cover.jpg into the album folder when embedding art.</summary>
    public bool WriteFolderCover
    {
        get => db.GetSetting("write_folder_cover") == "1";
        set => db.SetSetting("write_folder_cover", value ? "1" : "0");
    }

    /// <summary>Tag editor: resize art before embedding.</summary>
    public bool ResizeCoverOnEmbed
    {
        get => db.GetSetting("resize_cover") != "0";
        set => db.SetSetting("resize_cover", value ? "1" : "0");
    }

    public int CoverMaxPx
    {
        get => int.TryParse(db.GetSetting("cover_max_px"), out var v) && v >= 100 ? v : 1000;
        set => db.SetSetting("cover_max_px", value.ToString(CultureInfo.InvariantCulture));
    }

    public int CoverJpegQuality
    {
        get => int.TryParse(db.GetSetting("cover_quality"), out var v) && v is >= 50 and <= 100 ? v : 90;
        set => db.SetSetting("cover_quality", value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Online lookup: the free AcoustID application key (identify songs by sound). Empty = not set up.</summary>
    public string AcoustIdKey
    {
        get => db.GetSetting("acoustid_key") ?? "";
        set => db.SetSetting("acoustid_key", value.Trim());
    }

    /// <summary>Sync: show the preview before syncing.</summary>
    public bool SyncPreview
    {
        get => db.GetSetting("sync_preview") != "0";
        set => db.SetSetting("sync_preview", value ? "1" : "0");
    }

    /// <summary>Albums page: "grid" (covers), "list" (albums with their songs) or "gallery" (big cover and a strip).</summary>
    public string AlbumsView
    {
        get => db.GetSetting("albums_view") is "list" or "gallery" ? db.GetSetting("albums_view")! : "grid";
        set => db.SetSetting("albums_view", value);
    }

    /// <summary>What Favorites shows: "songs", "albums" or "artists".</summary>
    public string FavoritesView
    {
        get => db.GetSetting("favorites_view") is "albums" or "artists" ? db.GetSetting("favorites_view")! : "songs";
        set => db.SetSetting("favorites_view", value);
    }

    public const int MinTileSize = 120, MaxTileSize = 360, DefaultTileSize = 180;

    /// <summary>Albums page: width of the covers in the grid, in pixels.</summary>
    public int AlbumTileSize
    {
        get => int.TryParse(db.GetSetting("album_tile_size"), out var v) ? Math.Clamp(v, MinTileSize, MaxTileSize) : DefaultTileSize;
        set => db.SetSetting("album_tile_size", Math.Clamp(value, MinTileSize, MaxTileSize).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Z to A instead of A to Z on a library page ("albums", "artists", "genres", "songs").</summary>
    public bool SortDescending(string page) => db.GetSetting("sort_desc_" + page) == "1";

    public void SetSortDescending(string page, bool value) => db.SetSetting("sort_desc_" + page, value ? "1" : "0");

    /// <summary>A sidebar section ("Library", "Playlists", "Devices") folded away by clicking its name.</summary>
    public bool SidebarSectionCollapsed(string section) => db.GetSetting("sidebar_collapsed_" + section) == "1";

    public void SetSidebarSectionCollapsed(string section, bool value) => db.SetSetting("sidebar_collapsed_" + section, value ? "1" : "0");

    /// <summary>Which Library pages the sidebar shows and in what order (see <see cref="SidebarLayout"/>). Empty = the default.</summary>
    public string SidebarLibrary
    {
        get => db.GetSetting("sidebar_library") ?? "";
        set => db.SetSetting("sidebar_library", value);
    }

    /// <summary>Online lookup: move "feat." artists from the Artist into the title ("Song (feat. X)"). On by default.</summary>
    public bool FeaturedInTitle
    {
        get => db.GetSetting("featured_in_title") != "0";
        set => db.SetSetting("featured_in_title", value ? "1" : "0");
    }
}
