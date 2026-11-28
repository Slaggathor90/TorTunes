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

    /// <summary>Albums page: show albums as one scrolling list with their songs instead of a grid of covers.</summary>
    public bool AlbumsAsList
    {
        get => db.GetSetting("albums_view") == "list";
        set => db.SetSetting("albums_view", value ? "list" : "grid");
    }

    /// <summary>Online lookup: move "feat." artists from the Artist into the title ("Song (feat. X)"). On by default.</summary>
    public bool FeaturedInTitle
    {
        get => db.GetSetting("featured_in_title") != "0";
        set => db.SetSetting("featured_in_title", value ? "1" : "0");
    }
}
