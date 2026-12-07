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

    /// <summary>Awaits and Progress reports started on the UI thread come back to it, in order (the shared sync code relies on that).</summary>
    private sealed class Context(HostDispatcher owner) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => owner.TryEnqueue(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) { if (owner.HasThreadAccess) d(state); else { using var done = new ManualResetEventSlim(); owner.TryEnqueue(() => { try { d(state); } finally { done.Set(); } }); done.Wait(); } }
    }

    /// <summary>Runs work on the UI thread and gives back its result.</summary>
    public Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        TryEnqueue(async () => { try { tcs.SetResult(await work()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    private void Loop()
    {
        SynchronizationContext.SetSynchronizationContext(new Context(this));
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
