using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>The choices the pages remember (stored by the shared <see cref="AppSettings"/>, the same names Windows uses).</summary>
public static class SettingsMethods
{
    private static readonly string[] SortPages = ["albums", "artists", "genres"];

    private static object Ffmpeg()
    {
        var found = FfmpegLocator.Find();
        var release = FfmpegRelease.Current;
        return new
        {
            found, canGet = release != null, version = release?.Version,
            text = found != null ? $"ffmpeg: {found}"
                : release != null ? "ffmpeg not found. Conversions, waveforms and identifying songs by sound need it. Use Get ffmpeg."
                : "ffmpeg not found. Conversions won't work.",
        };
    }

    private static object Group(IEnumerable<Component> items) => items.Select(c => new { c.Name, c.Licence, c.Url, c.Note }).ToList();

    public static void Register(Bridge bridge, LibraryService library)
    {
        var settings = new AppSettings(library.Db);

        // The Settings page: everything it shows and the choices it saves, with the same names Windows stores them under.
        bridge.Add("settings.get", _ => Task.FromResult<object?>(new
        {
            roots = library.Roots.GetAll().Select(r => new { r.Id, r.Path }).ToList(),
            removed = library.Removed.Count(),
            home = new { enabled = library.Home.Enabled, status = library.HomeStatus },
            resizeCover = settings.ResizeCoverOnEmbed, coverMaxPx = settings.CoverMaxPx, coverQuality = settings.CoverJpegQuality,
            folderCover = settings.WriteFolderCover, acoustIdKey = settings.AcoustIdKey, syncPreview = settings.SyncPreview,
            ffmpeg = Ffmpeg(),
            dataFolder = Path.GetDirectoryName(library.Db.FilePath)!,
            logsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorTunes", "logs"), // where the sync engine writes its logs
            about = new
            {
                version = AboutInfo.VersionLine(typeof(SettingsMethods).Assembly.GetName().Version), summary = AboutInfo.Summary,
                components = Group(AboutInfo.Components.Where(c => c.Name != "Windows App SDK")), services = Group(AboutInfo.Services),
            },
        }));

        bridge.Add("settings.set", args =>
        {
            if (args.TryGetProperty("resizeCover", out var rc)) settings.ResizeCoverOnEmbed = rc.ValueKind == System.Text.Json.JsonValueKind.True;
            if (args.TryGetProperty("coverMaxPx", out _)) settings.CoverMaxPx = Math.Clamp(Int(args, "coverMaxPx", 1000), 200, 4000);
            if (args.TryGetProperty("coverQuality", out _)) settings.CoverJpegQuality = Math.Clamp(Int(args, "coverQuality", 90), 50, 100);
            if (args.TryGetProperty("folderCover", out var fc)) settings.WriteFolderCover = fc.ValueKind == System.Text.Json.JsonValueKind.True;
            if (args.TryGetProperty("syncPreview", out var sp)) settings.SyncPreview = sp.ValueKind == System.Text.Json.JsonValueKind.True;
            if (args.TryGetProperty("acoustIdKey", out _)) settings.AcoustIdKey = Str(args, "acoustIdKey", "");
            return Task.FromResult<object?>(null);
        });

        // Customize sidebar: the whole layout, in the saved format (shared SidebarLayout). "reset" puts the default back.
        bridge.Add("sidebar.set", args =>
        {
            if (Bool(args, "reset")) { settings.SidebarLibrary = ""; return Task.FromResult<object?>(null); }
            var rows = args.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("tag").GetString() ?? "", r.GetProperty("on").GetBoolean())).ToList();
            if (!rows.Any(r => r.Item2)) throw new ArgumentException("Keep at least one page on.");
            settings.SidebarLibrary = SidebarLayout.Serialize(rows);
            return Task.FromResult<object?>(null);
        });

        bridge.Add("library.removeRoot", args => { library.RemoveRoot(Int(args, "id", 0)); return Task.FromResult<object?>(null); });
        bridge.Add("library.rescan", async args => { await library.RescanAsync(force: Bool(args, "force")); return null; });

        bridge.Add("library.restoreRemoved", async _ =>
        {
            var paths = library.Removed.RestoreAll();
            await library.RefreshFilesAsync(paths);
            return null;
        });

        // The Library disk switch. Turning it on first backs up the database (shared HomeCoordinator.Enable).
        bridge.Add("home.set", async args =>
        {
            if (!Bool(args, "enabled")) { library.Home.Enabled = false; return new { status = "Off. What is already on the disk stays there." }; }
            var backup = await Task.Run(library.Home.Enable);
            await library.SyncHomeAsync();
            return new { status = library.HomeStatus + "  Backup of the database before switching on: " + backup };
        });

        bridge.Add("ffmpeg.get", async _ =>
        {
            var release = FfmpegRelease.Current ?? throw new InvalidOperationException("There is no ffmpeg download for this computer.");
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TorTunes");
            var folder = FfmpegLocator.DownloadedFolder ?? throw new InvalidOperationException("No place to keep ffmpeg.");
            await new FfmpegInstaller(http).InstallAsync(release, folder);
            return Ffmpeg();
        });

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
