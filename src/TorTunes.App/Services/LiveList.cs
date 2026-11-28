using System.Collections.ObjectModel;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>
/// Updates on-screen lists in place after the library reloads (tag edits, scans), so the views don't blink or jump
/// back to the top: songs and albums that didn't change keep their old object and stay on screen untouched; only the
/// edited ones are swapped for their new version.
/// </summary>
public static class LiveList
{
    /// <summary>Same file with the same tags and art (the library hands out new objects on every reload).</summary>
    public static bool SameTrack(Track a, Track b) =>
        a.Id == b.Id && a.MtimeTicks == b.MtimeTicks && a.Size == b.Size && a.TagHash == b.TagHash &&
        a.CoverHash == b.CoverHash && a.HasCover == b.HasCover && a.Path == b.Path;

    public static bool SameAlbum(Album a, Album b) =>
        a.Key == b.Key && a.Title == b.Title && a.Artist == b.Artist && a.Tracks.Count == b.Tracks.Count &&
        a.Tracks.Zip(b.Tracks).All(p => ReferenceEquals(p.First, p.Second) || SameTrack(p.First, p.Second));

    /// <summary>The fresh list, but with the old object wherever nothing changed.</summary>
    public static List<T> Reuse<T, TKey>(IEnumerable<T> old, IEnumerable<T> fresh, Func<T, TKey> key, Func<T, T, bool> same)
        where TKey : notnull
    {
        var byKey = new Dictionary<TKey, T>();
        foreach (var o in old) byKey.TryAdd(key(o), o);
        return fresh.Select(n => byKey.TryGetValue(key(n), out var o) && same(o, n) ? o : n).ToList();
    }

    public static List<Track> ReuseTracks(IEnumerable<Track> old, IEnumerable<Track> fresh) =>
        Reuse(old, fresh, t => t.Id, SameTrack);

    /// <summary>Albums from fresh tracks, keeping unchanged albums (and their songs) as the old objects.</summary>
    public static List<Album> ReuseAlbums(IEnumerable<Album> old, IEnumerable<Album> fresh) =>
        Reuse(old, fresh, a => a.Key, SameAlbum);

    /// <summary>
    /// Makes <paramref name="target"/> hold <paramref name="source"/> with as few changes as possible: items whose
    /// object is unchanged aren't touched, changed ones are replaced where they are, and only real additions,
    /// removals and moves are applied. A list bound to it keeps its scroll position and selection.
    /// </summary>
    public static void Update<T, TKey>(ObservableCollection<T> target, IReadOnlyList<T> source, Func<T, TKey> key)
        where TKey : notnull
    {
        var cmp = EqualityComparer<TKey>.Default;
        var wanted = new HashSet<TKey>(source.Select(key));
        if (target.Count(t => !wanted.Contains(key(t))) > 400)
        {
            // Mostly different (e.g. another artist): start over rather than removing hundreds one by one.
            target.Clear();
            foreach (var x in source) target.Add(x);
            return;
        }
        for (int i = target.Count - 1; i >= 0; i--)
            if (!wanted.Contains(key(target[i]))) target.RemoveAt(i);

        int searches = 0;
        for (int i = 0; i < source.Count; i++)
        {
            var s = source[i];
            var k = key(s);
            if (i < target.Count && cmp.Equals(key(target[i]), k))
            {
                if (!ReferenceEquals(target[i], s)) target[i] = s;
                continue;
            }
            // Completely reordered (a new sort, say): rebuilding is quicker than moving items one by one.
            if (++searches > 400)
            {
                target.Clear();
                foreach (var x in source) target.Add(x);
                return;
            }
            int j = -1;
            for (int x = i + 1; x < target.Count; x++)
                if (cmp.Equals(key(target[x]), k)) { j = x; break; }
            if (j >= 0)
            {
                target.Move(j, i);
                if (!ReferenceEquals(target[i], s)) target[i] = s;
            }
            else target.Insert(i, s);
        }
        while (target.Count > source.Count) target.RemoveAt(target.Count - 1);
    }
}
