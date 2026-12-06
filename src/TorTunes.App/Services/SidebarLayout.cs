namespace TorTunes.App.Services;

/// <summary>One page in the sidebar's Library section.</summary>
public sealed record SidebarEntry(string Tag, string Title, string Glyph);

/// <summary>
/// Which Library pages the sidebar shows, and in what order. Saved as a comma list of tags, with "-" in front of a
/// hidden one: "recent,-played,albums". Pages missing from the saved text (a newer version added one) show up at the end.
/// </summary>
public static class SidebarLayout
{
    /// <summary>Every Library page, in the default order.</summary>
    public static readonly IReadOnlyList<SidebarEntry> All =
    [
        new("recent", "Recently Added", ""),
        new("played", "Recently Played", ""),
        new("mostplayed", "Most Played", ""),
        new("favorites", "Favorites", ""),
        new("albums", "Albums", ""),
        new("artists", "Artists", ""),
        new("genres", "Genres", ""),
        new("songs", "Songs", ""),
    ];

    public static SidebarEntry? Find(string tag) => All.FirstOrDefault(e => e.Tag == tag);

    /// <summary>The saved layout as an ordered list; empty or unreadable text gives the default (everything shown).</summary>
    public static List<(SidebarEntry Entry, bool On)> Parse(string? saved)
    {
        var result = new List<(SidebarEntry, bool)>();
        var seen = new HashSet<string>();
        foreach (var raw in (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var on = !raw.StartsWith('-');
            if (Find(raw.TrimStart('-')) is { } entry && seen.Add(entry.Tag)) result.Add((entry, on));
        }
        foreach (var entry in All)
            if (seen.Add(entry.Tag)) result.Add((entry, true));
        // Hiding everything would leave no page to start on.
        if (!result.Any(r => r.Item2)) result = All.Select(e => (e, true)).ToList();
        return result;
    }

    public static string Serialize(IEnumerable<(string Tag, bool On)> items) =>
        string.Join(',', items.Select(i => (i.On ? "" : "-") + i.Tag));
}
