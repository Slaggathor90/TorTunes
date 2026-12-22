namespace TorTunes.Shared;

/// <summary>
/// The Random button on Albums, Artists and Genres: picks one item from what the page shows.
/// Never the one already open (if there is another), never "No genre" (if there is another), and not one of the recent picks.
/// One picker per page type; it remembers only while the app runs. It holds keys, so items that leave the library are ignored.
/// </summary>
public sealed class RandomPicker
{
    /// <summary>Most picks remembered (never more than half of the items shown).</summary>
    public const int MaxMemory = 20;

    private readonly Func<int, int> _next;
    private readonly List<string> _recent = []; // oldest first

    /// <param name="next">Gives a number from 0 up to (not including) the argument. Replace in tests.</param>
    public RandomPicker(Func<int, int>? next = null) => _next = next ?? Random.Shared.Next;

    /// <summary>The key to open, or null when nothing is shown.</summary>
    /// <param name="shown">Keys of what the page shows now (so a search limits the choice).</param>
    /// <param name="current">The key that is open or selected now.</param>
    /// <param name="avoid">A key to skip when there is another choice ("No genre").</param>
    public string? Pick(IReadOnlyList<string> shown, string? current, string? avoid = null)
    {
        var items = shown.Distinct().ToList();
        if (items.Count == 0) return null;

        var pool = items.Where(k => k != avoid).ToList();
        if (pool.Count == 0) pool = items;
        var notCurrent = pool.Where(k => k != current).ToList();
        if (notCurrent.Count == 0) notCurrent = pool;

        var cap = Math.Min(MaxMemory, items.Count / 2);
        var recent = new HashSet<string>(_recent.Skip(Math.Max(0, _recent.Count - cap)));
        var fresh = notCurrent.Where(k => !recent.Contains(k)).ToList();
        var candidates = fresh.Count > 0 ? fresh : notCurrent;

        var pick = candidates[_next(candidates.Count)];
        _recent.Remove(pick);
        _recent.Add(pick);
        if (_recent.Count > MaxMemory) _recent.RemoveRange(0, _recent.Count - MaxMemory);
        return pick;
    }
}
