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
