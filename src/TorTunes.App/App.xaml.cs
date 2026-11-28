using Microsoft.UI.Xaml;
using TorTunes.App.Services;

namespace TorTunes.App;

public partial class App : Application
{
    public static LibraryService Library { get; private set; } = null!;
    public static MainWindow MainWindow { get; internal set; } = null!;

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorTunes");

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Library = new LibraryService(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        _ = new MainWindow(); // assigns App.MainWindow itself, before any page loads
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
