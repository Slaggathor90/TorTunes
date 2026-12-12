using TorTunes.Sync.Models;
namespace TorTunes.Sync;

/// <summary>
/// Every file under the target folder with its size, read in one pass. Much faster than checking files one by one
/// on an SD card, and reused while the selection is being edited.
/// </summary>
public sealed class DestinationSnapshot
{
    private readonly Dictionary<string, long> _sizes;

    private DestinationSnapshot(Dictionary<string, long> sizes) => _sizes = sizes;

    public static DestinationSnapshot Empty { get; } = new([]);

    public static DestinationSnapshot Take(string target)
    {
        var map = new Dictionary<string, long>();
        if (!Directory.Exists(target)) return new DestinationSnapshot(map);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var fi in new DirectoryInfo(target).EnumerateFiles("*", opts))
        {
            var rel = Path.GetRelativePath(target, fi.FullName);
            map[SyncStore.DestKey(rel)] = fi.Length;
        }
        return new DestinationSnapshot(map);
    }

    /// <summary>What the card held at the last sync, from the manifest: for planning while the card isn't connected.</summary>
    public static DestinationSnapshot FromManifest(IEnumerable<ManifestEntry> manifest)
    {
        var map = new Dictionary<string, long>();
        foreach (var e in manifest) map[SyncStore.DestKey(e.DestPath)] = e.OutSize;
        return new DestinationSnapshot(map);
    }

    /// <summary>Size of the file at this target-relative path, or null if it doesn't exist.</summary>
    public long? Size(string rel) => _sizes.TryGetValue(SyncStore.DestKey(rel), out var s) ? s : null;

    public bool Exists(string rel) => _sizes.ContainsKey(SyncStore.DestKey(rel));

    public int Count => _sizes.Count;
}
