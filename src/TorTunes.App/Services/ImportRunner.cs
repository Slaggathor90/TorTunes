namespace TorTunes.App.Services;

/// <summary>Starts and stops the running import (shared: <see cref="ImportOperations"/>), reporting to the sidebar card.</summary>
public static class ImportRunner
{
    public static bool IsRunning => App.Imports.IsRunning;

    public static Task StopAsync() => App.Imports.StopAsync();

    public static Task RunAsync(ImportRequest request) => App.Imports.RunAsync(request, App.MainWindow.ImportCard);
}
