using Microsoft.UI.Dispatching;

namespace TorTunes.App.Services;

/// <summary>The Windows interface thread, for the shared services.</summary>
public sealed class WinUiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public bool HasThreadAccess => queue.HasThreadAccess;

    public bool TryEnqueue(Action work) => queue.TryEnqueue(() => work());

    public IUiTimer CreateTimer(TimeSpan interval, Action tick)
    {
        var timer = queue.CreateTimer();
        timer.Interval = interval;
        timer.Tick += (_, _) => tick();
        return new Timer(timer);
    }

    private sealed class Timer(DispatcherQueueTimer timer) : IUiTimer
    {
        public void Start() => timer.Start();
        public void Stop() => timer.Stop();
    }
}