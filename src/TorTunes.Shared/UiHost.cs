namespace TorTunes.Shared;

/// <summary>
/// Runs code on the interface's own thread. Each interface (Windows WinUI, the Mac helper's bridge) provides one,
/// so the services never touch a UI toolkit.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>True when the caller is already on the interface thread.</summary>
    bool HasThreadAccess { get; }

    /// <summary>Queues <paramref name="work"/> on the interface thread. False if it couldn't be queued (shutting down).</summary>
    bool TryEnqueue(Action work);

    /// <summary>A repeating timer whose <paramref name="tick"/> runs on the interface thread. Not started until <c>Start</c>.</summary>
    IUiTimer CreateTimer(TimeSpan interval, Action tick);
}

public interface IUiTimer
{
    void Start();
    void Stop();
}

/// <summary>Short messages shown to the user: the notice bar in Windows, the matching banner on Mac.</summary>
public interface IAppNotices
{
    void ShowInfo(string message, string? actionText = null, Action? action = null);
    void ShowError(string message, string? title = null);
    void ShowBusy(string message);
    void HideBusy();
}

/// <summary>Where unexpected errors go. The interface sets <see cref="Handler"/> (Windows writes errors.log).</summary>
public static class ErrorLog
{
    public static Action<Exception> Handler { get; set; } = _ => { };

    public static void Log(Exception? ex)
    {
        if (ex != null) Handler(ex);
    }
}

/// <summary>
/// Notices that can be wired up after the services exist: the interface sets <see cref="Target"/> once it has a
/// window to show them in. Until then messages are dropped.
/// </summary>
public sealed class NoticeHub : IAppNotices
{
    public IAppNotices? Target { get; set; }

    public void ShowInfo(string message, string? actionText = null, Action? action = null) => Target?.ShowInfo(message, actionText, action);
    public void ShowError(string message, string? title = null) => Target?.ShowError(message, title);
    public void ShowBusy(string message) => Target?.ShowBusy(message);
    public void HideBusy() => Target?.HideBusy();
}

/// <summary>Moving files to the system's trash: the Recycle Bin on Windows, the Trash on Mac. Never a permanent delete.</summary>
public interface ITrash
{
    /// <summary>What the user calls it: "Recycle Bin" or "Trash".</summary>
    string Name { get; }

    /// <summary>Moves the files to the trash; returns how many are gone afterwards.</summary>
    int Send(IReadOnlyList<string> paths);

    /// <summary>Removes folders that were left empty after <paramref name="deletedFiles"/> went, up to <paramref name="top"/>.</summary>
    void RemoveEmptyFolders(IEnumerable<string> deletedFiles, string top, bool keepTop = false);
}

/// <summary>Things that differ per operating system: what the file manager is called and how to open it.</summary>
public interface IPlatform
{
    /// <summary>"File Explorer" or "Finder".</summary>
    string FileManagerName { get; }

    /// <summary>Opens the file manager with this file selected.</summary>
    void ShowInFileManager(string filePath);

    /// <summary>Opens a text file in the system's text viewer.</summary>
    void OpenTextFile(string filePath);

    /// <summary>Opens this folder in the file manager.</summary>
    void OpenFolder(string folderPath);

    /// <summary>The menu text "Show in File Explorer" / "Show in Finder".</summary>
    string ShowInText => $"Show in {FileManagerName}";
}
