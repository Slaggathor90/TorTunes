using System.Text;
using TorTunes.Core.Library;
using TorTunes.MacHost;
using TorTunes.Shared;

// stdout belongs to the bridge. Anything else that writes to the console (now or in a library) goes to stderr instead.
var bridgeOut = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(Console.Error);
ErrorLog.Handler = ex => Console.Error.WriteLine(ex);

// The library cache lives in the Mac's usual place (TORTUNES_DB still overrides it, for tests).
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TORTUNES_DB")))
    Environment.SetEnvironmentVariable("TORTUNES_DB", Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorTunes", "library.db")); // ~/Library/Application Support

Volumes.Locator = new MacVolumeLocator();
TorTunes.Sync.VolumeInfo.Catalog = new TorTunes.Sync.MacVolumeCatalog();
// Where "Get ffmpeg" puts the app's own copy (the same place Windows uses under its data folder).
TorTunes.Core.Audio.FfmpegLocator.DownloadedFolder = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorTunes", "ffmpeg");

var bridge = new Bridge(Console.In, bridgeOut);
var ui = new HostDispatcher();
// Which library: `--library <file>` from the app, else the one open last time. Nothing remembered: the app asks (New/Open) and restarts us.
var libraryFileArg = args.SkipWhile(a => a != "--library").Skip(1).FirstOrDefault();
var start = TorTunes.Core.Home.LibraryOpener.Start(TorTunes.Core.Home.LibraryRegistry.ForThisComputer(), libraryFileArg);
using var library = new LibraryService(ui, start.Location);
var (albums, songs) = LibraryMethods.Register(bridge, library);

// No sound (BASS missing, no output device) must not stop the library from working: playback methods then answer with the reason.
PlayerService? player = null;
string? playerProblem = null;
try { player = new PlayerService(ui, library, TorTunes.Playback.OutputMode.Shared); }
catch (Exception ex) { playerProblem = $"Playback isn't available: {ex.Message}"; Console.Error.WriteLine(ex); }
using var playerDisposer = player;
// Songs in the play queue follow tag edits and rescans (as on Windows).
if (player != null) library.Changed += (_, _) => player.RefreshTracks(library.AllTracks);
var favorites = new FavoritesService(ui, library.Db);
LibraryMethods.IsFavorite = favorites.IsFavorite;
LibraryMethods.IsArtistFavorite = a => favorites.IsFavorite(TorTunes.Core.Data.FavoriteType.Artist, a.Albums[0].Tracks[0].ArtistUid);
LibraryMethods.IsAlbumFavorite = a => favorites.IsFavorite(TorTunes.Core.Data.FavoriteType.Album, a.Tracks[0].AlbumUid);
SettingsMethods.Register(bridge, library);
LibraryFileMethods.Register(bridge, TorTunes.Core.Home.LibraryRegistry.ForThisComputer(), start, () => Environment.Exit(0));
favorites.Changed += (_, _) =>
{
    library.RequestHomeSync();
    bridge.Emit("favorites.changed", new { });
    if (player != null) bridge.Emit("player.state", PlayerMethods.State(player, library)); // the playing song's heart
};
library.HomeChanged += (_, _) => { favorites.Reload(); library.Playlists.RaiseChanged(); }; // hearts and playlists from the library disk
BrowseMethods.Register(bridge, library, favorites, albums);
PlaylistMethods.Register(bridge, library);
var sync = new TorTunes.Shared.SyncService(ui, library);
DeviceMethods.Register(bridge, sync);
WaveformMethods.Register(bridge, library);
PlayerMethods.Register(bridge, ui, player, library, albums, songs, playerProblem);

var notices = new MacNotices(bridge);
var tagOps = new TagOperations(library, new AppSettings(library.Db), notices);
TagMethods.Register(bridge, library, tagOps, notices);
LookupMethods.Register(bridge, library, tagOps);
if (player != null) SongMenuMethods.Register(bridge, library, tagOps, new DeleteOperations(library, player, notices, new MacTrash()));
SyncMethods.Register(bridge, sync, library, ui, new AppSettings(library.Db), notices);
var imports = new ImportSession(bridge, library, new ImportOperations(library, tagOps, new MacTrash()));
ImportMethods.Register(bridge, imports);
LookupMethods.ImportSources = imports.Sources;

_ = library.StartAsync(); // scan in the background; the app hears about it through events
await bridge.RunAsync();  // ends when the app closes our input
