using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

/// <summary>A stand-in for the interface thread: runs work at once (or holds it until told), and counts timers.</summary>
public sealed class FakeUi : IUiDispatcher
{
    private readonly List<Action> _held = [];

    /// <summary>When false, queued work is held until <see cref="RunQueued"/>.</summary>
    public bool RunImmediately { get; set; } = true;
    public bool OnUiThread { get; set; } = true;
    public bool HasThreadAccess => OnUiThread;

    public bool TryEnqueue(Action work)
    {
        if (RunImmediately) work(); else _held.Add(work);
        return true;
    }

    public int Queued => _held.Count;

    public void RunQueued()
    {
        var work = _held.ToList();
        _held.Clear();
        foreach (var w in work) w();
    }

    public IUiTimer CreateTimer(TimeSpan interval, Action tick) => new FakeTimer();

    private sealed class FakeTimer : IUiTimer
    {
        public void Start() { }
        public void Stop() { }
    }
}
