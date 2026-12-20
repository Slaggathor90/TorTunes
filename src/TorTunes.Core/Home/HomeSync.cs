namespace TorTunes.Core.Home;

public enum HomeOutcome
{
    Unchanged,
    /// <summary>The disk got something new from this computer.</summary>
    Wrote,
    /// <summary>This computer got something new from the disk.</summary>
    Took,
    /// <summary>Both directions.</summary>
    Both,
    /// <summary>The file is damaged or from a newer TorTunes: left alone, nothing written.</summary>
    Blocked,
}

/// <summary>One kind of data (playlists, favorites…) as this computer holds it.</summary>
public interface IHomeDomain
{
    /// <summary>File name inside the .tortunes folder.</summary>
    string FileName { get; }

    /// <summary>At the very same change time, the disk's version wins (ids: whoever wrote first is the master).</summary>
    bool DiskWinsTies => false;

    /// <summary>Everything this computer has, deletions as tombstones.</summary>
    IReadOnlyList<HomeItem> Export();

    /// <summary>Applies items that are newer than what this computer has (already filtered by the merge).</summary>
    void Import(IReadOnlyList<HomeItem> newer);
}

/// <summary>
/// Per item, the newer change wins; at the very same moment a fixed tie-break decides; items on one side only are kept, deletions included.
/// The same rule favorites.json uses (SYNC-FORMAT.md), so merging is safe to repeat and never loses an item.
/// </summary>
public static class HomeSync
{
    public static HomeOutcome Sync(string folder, string writer, IHomeDomain domain)
    {
        var path = Path.Combine(folder, domain.FileName);
        var disk = HomeFile.Read(path);
        if (disk.State == HomeReadState.Unreadable) return HomeOutcome.Blocked;

        var local = domain.Export().ToDictionary(i => i.Key);
        var onDisk = disk.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.MaxBy(i => i.ChangedTicks)!);

        var forLocal = onDisk.Values.Where(d => !local.TryGetValue(d.Key, out var l) || Beats(d, l, domain.DiskWinsTies, diskSide: true)).ToList();
        var forDisk = local.Values.Where(l => !onDisk.TryGetValue(l.Key, out var d) || Beats(l, d, domain.DiskWinsTies, diskSide: false)).ToList();

        bool took = false;
        if (forLocal.Count > 0)
        {
            domain.Import(forLocal);
            // Items the import had to skip (a song or folder this computer doesn't have) don't count as taken,
            // or every pass would look like a change and trigger a reload.
            var after = domain.Export().ToDictionary(i => i.Key);
            took = forLocal.Any(d => after.TryGetValue(d.Key, out var l) && !Beats(d, l, domain.DiskWinsTies, diskSide: true));
        }
        if (forDisk.Count > 0 || (disk.State == HomeReadState.Missing && local.Count > 0))
        {
            var merged = new Dictionary<string, HomeItem>(onDisk);
            foreach (var i in forDisk) merged[i.Key] = i;
            HomeFile.Write(path, writer, merged.Values);
        }
        return (took, forDisk.Count > 0) switch
        {
            (true, true) => HomeOutcome.Both, (true, false) => HomeOutcome.Took, (false, true) => HomeOutcome.Wrote, _ => HomeOutcome.Unchanged,
        };
    }

    /// <summary>Newer wins; at the very same moment the larger text wins, so both computers settle on the same answer.</summary>
    private static bool Beats(HomeItem a, HomeItem b, bool diskWinsTies, bool diskSide) =>
        a.ChangedTicks != b.ChangedTicks ? a.ChangedTicks > b.ChangedTicks
        : a.ValueJson == b.ValueJson && a.Deleted == b.Deleted ? false
        : diskWinsTies ? diskSide
        : a.Deleted != b.Deleted ? a.Deleted
        : string.CompareOrdinal(a.ValueJson, b.ValueJson) > 0;
}
