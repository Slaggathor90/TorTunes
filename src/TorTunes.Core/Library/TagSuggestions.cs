using TorTunes.Core.Models;

namespace TorTunes.Core.Library;

/// <summary>
/// Suggestions for the tag editor's boxes: names already in the library (so the same artist is always spelled the same
/// way), and disc and track numbers taken from the rest of an album.
/// </summary>
public static class TagSuggestions
{
    private static readonly StringComparer Cmp = StringComparer.CurrentCultureIgnoreCase;

    /// <summary>The values in use, one spelling each (the most common), sorted.</summary>
    public static List<string> Names(IEnumerable<Track> tracks, params Func<Track, string?>[] fields) =>
        tracks.SelectMany(t => fields.Select(f => f(t)?.Trim() ?? "")).Where(v => v.Length > 0)
            .GroupBy(v => v, Cmp)
            .Select(g => g.GroupBy(v => v).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key)
            .OrderBy(v => v, Cmp).ToList();

    /// <summary>
    /// The names that contain what was typed (ignoring case): names that start with it first, then names with a word
    /// that starts with it, then the rest. Nothing typed: every name.
    /// </summary>
    public static List<string> Filter(IReadOnlyList<string> names, string typed)
    {
        var f = typed.Trim();
        if (f.Length == 0) return [.. names];
        int Rank(string n)
        {
            var i = n.IndexOf(f, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) return -1;
            if (i == 0) return 0;
            return char.IsLetterOrDigit(n[i - 1]) ? 2 : 1;
        }
        return names.Select(n => (n, r: Rank(n))).Where(x => x.r >= 0).OrderBy(x => x.r).Select(x => x.n).ToList();
    }

    /// <summary>
    /// The songs in <paramref name="pool"/> that are on the same album (title plus album artist, or artist, ignoring
    /// case) as any of <paramref name="songs"/>.
    /// </summary>
    public static IEnumerable<Track> AlbumTracks(IEnumerable<Track> pool, IEnumerable<Track> songs)
    {
        var keys = songs.Select(Grouping.AlbumKey).ToHashSet();
        return pool.Where(t => keys.Contains(Grouping.AlbumKey(t)));
    }

    /// <summary>The disc numbers the album's songs use, in order.</summary>
    public static List<string> DiscNumbers(IEnumerable<Track> albumTracks) =>
        albumTracks.Select(t => t.DiscNo).Where(n => n > 0).Distinct().Order().Select(n => n.ToString()).ToList();

    /// <summary>The album's "of" disc counts, most common first, then its highest disc number if that isn't one of them.</summary>
    public static List<string> DiscTotals(IEnumerable<Track> albumTracks)
    {
        var list = albumTracks.ToList();
        return Ranked(list.Select(t => t.DiscTotal), list.Select(t => t.DiscNo).DefaultIfEmpty(0).Max());
    }

    /// <summary>
    /// The album's "of" track counts, most common first, then its highest track number (or its song count, if that's
    /// higher) if that isn't one of them. <paramref name="disc"/> above 0: only that disc's songs.
    /// </summary>
    public static List<string> TrackTotals(IEnumerable<Track> albumTracks, int disc)
    {
        var list = albumTracks.Where(t => disc <= 0 || Math.Max(1, t.DiscNo) == disc).ToList();
        var counted = Math.Max(list.Select(t => t.TrackNo).DefaultIfEmpty(0).Max(), list.Count);
        return Ranked(list.Select(t => t.TrackTotal), counted);
    }

    private static List<string> Ranked(IEnumerable<int> tagged, int counted)
    {
        var values = tagged.Where(n => n > 0).GroupBy(n => n)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).ToList();
        if (counted > 0 && !values.Contains(counted)) values.Add(counted);
        return values.Select(n => n.ToString()).ToList();
    }
}
