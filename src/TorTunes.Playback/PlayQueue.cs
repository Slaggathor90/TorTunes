using TorTunes.Core.Models;

namespace TorTunes.Playback;

public enum RepeatMode { Off, All, One }

/// <summary>
/// The play queue: an ordered list with a current position, shuffle and repeat. Pure logic, no audio.
/// Items before <see cref="Index"/> are history, items after it are "Up next".
/// </summary>
public sealed class PlayQueue
{
    private readonly List<Track> _items = [];
    private List<Track>? _unshuffled; // original order while shuffled
    private readonly Random _rng;

    public PlayQueue(Random? rng = null) => _rng = rng ?? new Random();

    public IReadOnlyList<Track> Items => _items;
    public int Index { get; private set; } = -1;
    public Track? Current => Index >= 0 && Index < _items.Count ? _items[Index] : null;
    public RepeatMode Repeat { get; set; }
    public bool Shuffle => _unshuffled != null;

    public IEnumerable<Track> UpNext => Index + 1 < _items.Count ? _items.Skip(Index + 1) : [];

    public event EventHandler? Changed;

    /// <summary>Replaces the queue with <paramref name="tracks"/> and starts at <paramref name="start"/>.</summary>
    public void SetQueue(IEnumerable<Track> tracks, int start = 0)
    {
        _items.Clear();
        _items.AddRange(tracks);
        Index = _items.Count == 0 ? -1 : Math.Clamp(start, 0, _items.Count - 1);
        if (_unshuffled != null)
        {
            _unshuffled = [.. _items];
            ShuffleAfterCurrent();
        }
        OnChanged();
    }

    /// <summary>The track that should follow the current one. <paramref name="auto"/> = the current track ended by itself.</summary>
    public Track? PeekNext(bool auto)
    {
        if (_items.Count == 0) return null;
        if (auto && Repeat == RepeatMode.One) return Current;
        if (Index + 1 < _items.Count) return _items[Index + 1];
        return Repeat == RepeatMode.All ? _items[0] : null;
    }

    /// <summary>Moves to the next track. Returns it, or null at the end of the queue.</summary>
    public Track? Advance(bool auto)
    {
        if (_items.Count == 0) return null;
        if (auto && Repeat == RepeatMode.One) return Current;
        if (Index + 1 < _items.Count) Index++;
        else if (Repeat == RepeatMode.All) Index = 0;
        else return null;
        OnChanged();
        return Current;
    }

    /// <summary>Moves to the previous track (wraps with Repeat All). Returns it, or null if already at the start.</summary>
    public Track? Back()
    {
        if (_items.Count == 0) return null;
        if (Index > 0) Index--;
        else if (Repeat == RepeatMode.All) Index = _items.Count - 1;
        else return null;
        OnChanged();
        return Current;
    }

    public void JumpTo(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        Index = index;
        OnChanged();
    }

    /// <summary>"Play next": inserts right after the current track.</summary>
    public void PlayNext(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        _items.InsertRange(Index + 1, list);
        _unshuffled?.AddRange(list);
        if (Index < 0 && _items.Count > 0) Index = 0;
        OnChanged();
    }

    /// <summary>"Add to queue": appends at the end.</summary>
    public void Add(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        _items.AddRange(list);
        _unshuffled?.AddRange(list);
        if (Index < 0 && _items.Count > 0) Index = 0;
        OnChanged();
    }

    /// <summary>Reorders the queue. Indexes are absolute positions in <see cref="Items"/>.</summary>
    public void Move(int from, int to)
    {
        if (from < 0 || from >= _items.Count || to < 0 || to >= _items.Count || from == to) return;
        var t = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, t);
        if (Index == from) Index = to;
        else if (from < Index && to >= Index) Index--;
        else if (from > Index && to <= Index) Index++;
        OnChanged();
    }

    /// <summary>Replaces everything after the current track (used after drag-reordering "Up next").</summary>
    public void ReplaceUpNext(IEnumerable<Track> upNext)
    {
        var list = upNext.ToList();
        if (Index + 1 < _items.Count) _items.RemoveRange(Index + 1, _items.Count - Index - 1);
        _items.AddRange(list);
        if (Index < 0 && _items.Count > 0) Index = 0;
        OnChanged();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var t = _items[index];
        _items.RemoveAt(index);
        _unshuffled?.Remove(t);
        if (index < Index) Index--;
        else if (index == Index && Index >= _items.Count) Index = _items.Count - 1;
        OnChanged();
    }

    public void Clear()
    {
        _items.Clear();
        _unshuffled = _unshuffled == null ? null : [];
        Index = -1;
        OnChanged();
    }

    /// <summary>Turning shuffle on randomizes everything after the current track; turning it off restores the original order.</summary>
    public void SetShuffle(bool on)
    {
        if (on == Shuffle) return;
        if (on)
        {
            _unshuffled = [.. _items];
            ShuffleAfterCurrent();
        }
        else
        {
            var current = Current;
            _items.Clear();
            _items.AddRange(_unshuffled!);
            _unshuffled = null;
            Index = current == null ? (_items.Count > 0 ? 0 : -1) : _items.IndexOf(current);
        }
        OnChanged();
    }

    /// <summary>Replaces track objects (e.g. after a tag edit) without changing order.</summary>
    public void UpdateTracks(IReadOnlyDictionary<long, Track> byId)
    {
        bool any = false;
        for (int i = 0; i < _items.Count; i++)
            if (byId.TryGetValue(_items[i].Id, out var t) && !ReferenceEquals(t, _items[i])) { _items[i] = t; any = true; }
        if (_unshuffled != null)
            for (int i = 0; i < _unshuffled.Count; i++)
                if (byId.TryGetValue(_unshuffled[i].Id, out var t)) _unshuffled[i] = t;
        if (any) OnChanged();
    }

    private void ShuffleAfterCurrent()
    {
        // Current track moves to the front so it keeps playing; the rest is shuffled.
        var current = Current;
        var rest = _items.Where((_, i) => i != Index).ToList();
        for (int i = rest.Count - 1; i > 0; i--)
        {
            int j = _rng.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }
        _items.Clear();
        if (current != null) _items.Add(current);
        _items.AddRange(rest);
        Index = _items.Count == 0 ? -1 : 0;
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
