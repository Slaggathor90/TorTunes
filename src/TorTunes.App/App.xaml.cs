using Microsoft.UI.Xaml;
using TorTunes.App.Services;

namespace TorTunes.App;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static WinPlayerService Player { get; private set; } = null!;
    public static NoticeHub Notices { get; } = new();
    public static IPlatform Platform { get; } = new WindowsPlatform();
    public static TagOperations Tags { get; private set; } = null!;
    public static DeleteOperations Deletes { get; private set; } = null!;
    public static SyncOperations SyncOps { get; private set; } = null!;
    public static ImportOperations Imports { get; private set; } = null!;
    public static AppSettings Settings { get; private set; } = null!;
    public static Core.Library.CoverCache Covers { get; private set; } = null!;
    public static SyncService Sync { get; private set; } = null!;
    public static FavoritesService Favorites { get; private set; } = null!;
    public static MainWindow MainWindow { get; internal set; } = null!;

    /// <summary>One shared client so the one-request-per-second MusicBrainz limit holds across the whole app.</summary>
    public static Core.Lookup.MusicBrainzClient MusicBrainz { get; } = new();

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorTunes");

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Core.Breadcrumbs.Note($"unhandled UI error: {e.Exception?.GetType().Name}: {e.Exception?.Message}");
            LogError(e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError(e.Exception); e.SetObserved(); };
    }

    public static void LogError(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.AppendAllText(Path.Combine(DataFolder, "errors.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { /* nothing more we can do */ }
    }

    /// <summary>The library file TorTunes was opened with (double-clicked, or given on the command line), if any.</summary>
    private static string? ActivatedLibraryFile()
    {
        try
        {
            var a = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            if (a.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.File
                && a.Data is Windows.ApplicationModel.Activation.IFileActivatedEventArgs f && f.Files.FirstOrDefault()?.Path is { Length: > 0 } p)
                return p;
        }
        catch (Exception ex) { LogError(ex); }
        return Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.EndsWith(Core.Home.LibraryFile.Extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Starts TorTunes again (after Open Library chose another library: the next start opens the one chosen last).
    /// Saves what is open first.
    /// </summary>
    public static void Restart()
    {
        try { Sync.Dispose(); Player.Dispose(); Library.Dispose(); Core.Breadcrumbs.CleanExit(); }
        catch (Exception ex) { LogError(ex); }
        try { Microsoft.Windows.AppLifecycle.AppInstance.Restart(""); }
        catch (Exception ex) { LogError(ex); }
        Current.Exit(); // only reached if the restart didn't happen: the library is chosen, so opening TorTunes again gets it
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var ui = new WinUiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        ErrorLog.Handler = LogError;
        // What the app was doing is kept on disk; if the last session died without a clean exit, its trail goes in errors.log.
        var version = Windows.ApplicationModel.Package.Current.Id.Version;
        if (Core.Breadcrumbs.Start(DataFolder, $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}") is { } trail)
        {
            try { File.AppendAllText(Path.Combine(DataFolder, "errors.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] The last session ended without closing normally. Its last steps:\n{trail}\n\n"); }
            catch { }
        }
        TorTunes.Core.Audio.FfmpegLocator.DownloadedFolder = Path.Combine(DataFolder, "ffmpeg"); // where "Get ffmpeg" will put its copy
        // Library folders are remembered by disk, so they follow the disk if its drive letter changes.
        Core.Library.Volumes.Locator = new Sync.WindowsVolumeLocator();
        // Which library: the file that was double-clicked, else the one open last time (an older library gets its file now).
        // Nothing remembered, or the remembered one can't be found: the chooser asks (New, Open, Locate).
        var registry = Core.Home.LibraryRegistry.ForThisComputer();
        var start = Core.Home.LibraryOpener.Start(registry, ActivatedLibraryFile());
        if (start.Kind != Core.Home.StartKind.Open)
        {
            var chosen = await Services.LibraryChooser.ShowAsync(registry, start);
            if (chosen == null) { Core.Breadcrumbs.CleanExit(); Exit(); return; }
            start = new Core.Home.StartResult(Core.Home.StartKind.Open, chosen);
        }
        Library = new LibraryService(ui, start.Location);
        Settings = new AppSettings(Library.Db);
        Favorites = new FavoritesService(ui, Library.Db);
        Covers = new Core.Library.CoverCache(Core.Library.CoverCache.DefaultFolder);
        try
        {
            Player = new WinPlayerService(ui, Library, Settings.OutputMode, Settings.WasapiDevice) { Volume = Settings.Volume };
        }
        catch (Exception ex)
        {
            LogError(ex);
            throw;
        }
        Library.Changed += (_, _) => Player.RefreshTracks(Library.AllTracks);
        Favorites.Changed += (_, _) => Library.RequestHomeSync();
        Library.HomeChanged += (_, _) => { Favorites.Reload(); Library.Playlists.RaiseChanged(); };
        Sync = new SyncService(ui, Library);
        Sync.SyncFinished += (_, _) => Favorites.Reload(); // hearts from the JM21 show up right away
        Tags = new TagOperations(Library, Settings, Notices);
        Deletes = new DeleteOperations(Library, Player, Notices, new WindowsTrash());
        SyncOps = new SyncOperations(Sync, Settings, Notices);
        Imports = new ImportOperations(Library, Tags, new WindowsTrash());
        _ = new MainWindow(); // assigns App.MainWindow itself, before any page loads
        Player.SourceProvider = () => MainWindow.CurrentPlaySource();
        Notices.Target = MainWindow;
        Sync.Notices = Notices;
        MainWindow.Closed += (_, _) => { Sync.Dispose(); Player.Dispose(); Library.Dispose(); Core.Breadcrumbs.CleanExit(); };
        MainWindow.Activate();
        Run(Library.StartAsync());
    }

    /// <summary>Fire-and-forget that still logs failures.</summary>
    public static async void Run(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LogError(ex); }
    }
}
