using System.Collections.Concurrent;
using TorTunes.Shared;

namespace TorTunes.MacHost;

/// <summary>The helper has no window, so "the interface thread" is one worker thread with a queue. The engine's services use it as they would on Windows.</summary>
public sealed class HostDispatcher : IUiDispatcher
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;

    public HostDispatcher()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "TorTunes UI" };
        _thread.Start();
    }

    public bool HasThreadAccess => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public bool TryEnqueue(Action work)
    {
        try { return _queue.TryAdd(work); }
        catch (InvalidOperationException) { return false; }
    }

    public IUiTimer CreateTimer(TimeSpan interval, Action tick) => new Timer(this, interval, tick);

    private void Loop()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try { work(); }
            catch (Exception ex) { ErrorLog.Log(ex); }
        }
    }

    private sealed class Timer(HostDispatcher owner, TimeSpan interval, Action tick) : IUiTimer
    {
        private System.Threading.Timer? _timer;
        public void Start() => _timer ??= new System.Threading.Timer(_ => owner.TryEnqueue(tick), null, interval, interval);
        public void Stop() { _timer?.Dispose(); _timer = null; }
    }
}
