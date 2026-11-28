using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum PlanAction
{
    /// <summary>Not on the destination yet: copy or convert.</summary>
    Add,
    /// <summary>Audio or the file's profile outcome changed: re-copy or re-encode.</summary>
    Replace,
    /// <summary>Only tags or art changed: rewrite tags on the copy, no re-conversion.</summary>
    UpdateTags,
    /// <summary>Only the destination path changed (e.g. naming pattern).</summary>
    Move,
    /// <summary>Destination copy is missing or the wrong size: re-create it.</summary>
    Repair,
    /// <summary>No longer selected, or the master is gone: delete the copy.</summary>
    Delete,
    Unchanged,
}

public sealed class PlanItem
{
    public PlanAction Action { get; init; }
    public Track? Track { get; init; }
    public ManifestEntry? Existing { get; init; }
    /// <summary>Destination path relative to the target folder ('/' separated).</summary>
    public string DestPath { get; init; } = "";
    public FileDecision? Decision { get; init; }
    public string Signature { get; init; } = "";
    /// <summary>Bytes the new copy will take (estimated for conversions).</summary>
    public long EstimatedSize { get; init; }
    /// <summary>Bytes the current copy takes on the destination (0 if none).</summary>
    public long ExistingSize { get; init; }
    public string Reason { get; init; } = "";

    public bool PathChanged => Existing != null && !string.Equals(Existing.DestPath, DestPath, StringComparison.OrdinalIgnoreCase);
    public bool WritesFile => Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair or PlanAction.UpdateTags;
    public bool NeedsConversion => Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair && Decision?.Action == FileAction.Convert;
}

public sealed class SyncPlan
{
    public required Preset Preset { get; init; }
    public required string TargetDir { get; init; }
    public required List<PlanItem> Items { get; init; }
    public required List<ManifestEntry> Manifest { get; init; }
    public long FreeBytes { get; init; }
    public long TotalBytes { get; init; }

    /// <summary>Safety margin kept free on the destination.</summary>
    public const long Margin = 32L * 1024 * 1024;

    public IEnumerable<PlanItem> Of(PlanAction a) => Items.Where(i => i.Action == a);
    public int Count(PlanAction a) => Items.Count(i => i.Action == a);

    /// <summary>Music currently on the destination from this preset.</summary>
    public long SyncedBytes => Manifest.Sum(e => e.OutSize);
    /// <summary>New data to write (adds, replacements, repairs, tag rewrites).</summary>
    public long ToAddBytes => Items.Where(i => i.WritesFile).Sum(i => i.EstimatedSize);
    /// <summary>Existing copies that go away (deletes, plus old versions of replaced/rewritten files).</summary>
    public long ToRemoveBytes => Items.Where(i => i.Action == PlanAction.Delete || i.WritesFile).Sum(i => i.ExistingSize);
    /// <summary>Synced music that stays as it is.</summary>
    public long KeptBytes => Math.Max(0, SyncedBytes - ToRemoveBytes);
    public long OtherBytes => Math.Max(0, TotalBytes - FreeBytes - SyncedBytes);
    public long ProjectedFree => FreeBytes + ToRemoveBytes - ToAddBytes;
    public bool Fits => ProjectedFree >= Margin;
    public bool HasChanges => Items.Any(i => i.Action != PlanAction.Unchanged);
    public long NetChange => ToAddBytes - ToRemoveBytes;
}

/// <summary>Works out what a sync would do (SPEC §7.4 change detection) without touching anything.</summary>
public static class SyncPlanner
{
    public static string TargetDir(string destinationRoot, Preset p) =>
        PathUtil.Normalize(string.IsNullOrWhiteSpace(p.TargetSubfolder) ? destinationRoot : Path.Combine(destinationRoot, p.TargetSubfolder.Trim('\\', '/')));

    public static SyncPlan Plan(Preset preset, string destinationRoot, IReadOnlyList<Track> library,
        Func<long, IReadOnlyList<Track>> playlistTracks, List<ManifestEntry> manifest, IStorageInfo? storage = null)
    {
        var target = TargetDir(destinationRoot, preset);
        var selected = SelectionResolver.Resolve(preset.Selection, library, playlistTracks)
            .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var trackEntries = manifest.Where(e => e.Kind == EntryKind.Track).ToList();
        var byMaster = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        foreach (var e in trackEntries.Where(e => e.MasterKey.Length > 0))
            byMaster.TryAdd(e.MasterKey, e);
        var ownedPaths = manifest.Select(e => SyncStore.DestKey(e.DestPath)).ToHashSet();

        var multiDisc = library.GroupBy(Grouping.AlbumKey)
            .ToDictionary(g => g.Key, g => g.Any(t => t.DiscTotal > 1) || g.Select(t => Math.Max(1, t.DiscNo)).Distinct().Count() > 1);

        // Work out the wanted path for each selected track.
        var wanted = selected.Select(t =>
        {
            var d = ConversionRules.Decide(t, preset.Profile);
            var path = PathNaming.Build(preset.NamingPattern, t, d.OutExtension, multiDisc.GetValueOrDefault(Grouping.AlbumKey(t)));
            byMaster.TryGetValue(PathUtil.Key(t.Path), out var existing);
            return (Track: t, Decision: d, Path: path, Existing: existing);
        }).ToList();

        // Claim paths: tracks already at their wanted path first, then everyone else. Never take a path that holds
        // a file we didn't create; add " (2)" etc. instead.
        var claimed = new HashSet<string>();
        var finalPath = new Dictionary<Track, string>();
        foreach (var w in wanted.Where(w => w.Existing != null && SyncStore.DestKey(w.Existing.DestPath) == SyncStore.DestKey(w.Path)))
        {
            claimed.Add(SyncStore.DestKey(w.Path));
            finalPath[w.Track] = w.Existing!.DestPath;
        }
        foreach (var w in wanted.Where(w => !finalPath.ContainsKey(w.Track)))
        {
            var p = w.Path;
            for (int n = 2; claimed.Contains(SyncStore.DestKey(p)) || IsForeign(target, p, ownedPaths); n++)
                p = WithSuffix(w.Path, n);
            claimed.Add(SyncStore.DestKey(p));
            finalPath[w.Track] = p;
        }

        var items = new List<PlanItem>();
        var keptEntries = new HashSet<ManifestEntry>();
        foreach (var w in wanted)
        {
            var t = w.Track;
            var sig = w.Decision.Signature(preset.CoverMode, preset.CoverMaxPx);
            var dest = finalPath[t];
            var estimate = Estimate(t, w.Decision);
            var e = w.Existing;
            if (e == null)
            {
                items.Add(new PlanItem { Action = PlanAction.Add, Track = t, DestPath = dest, Decision = w.Decision, Signature = sig, EstimatedSize = estimate, Reason = w.Decision.Reason });
                continue;
            }
            keptEntries.Add(e);
            var full = Path.Combine(target, e.DestPath);
            var fi = new FileInfo(full);
            long existingSize = fi.Exists ? fi.Length : 0;
            PlanAction action;
            string reason;
            if (!fi.Exists) { action = PlanAction.Repair; reason = "Missing on destination"; }
            else if (fi.Length != e.OutSize) { action = PlanAction.Repair; reason = "Size on destination doesn't match"; }
            else if (e.MasterAudioHash != t.AudioHash) { action = PlanAction.Replace; reason = "Audio changed"; }
            else if (e.ProfileHash != sig) { action = PlanAction.Replace; reason = "Profile change affects this file"; }
            else if (e.MasterTagHash != t.TagHash) { action = PlanAction.UpdateTags; reason = "Tags or art changed"; }
            else if (!string.Equals(e.DestPath, dest, StringComparison.OrdinalIgnoreCase)) { action = PlanAction.Move; reason = "Destination name changed"; }
            else { action = PlanAction.Unchanged; reason = ""; }

            items.Add(new PlanItem
            {
                Action = action, Track = t, Existing = e, DestPath = dest, Decision = w.Decision, Signature = sig,
                EstimatedSize = action == PlanAction.UpdateTags ? e.OutSize : action is PlanAction.Unchanged or PlanAction.Move ? 0 : estimate,
                ExistingSize = existingSize, Reason = reason,
            });
        }

        var libraryKeys = library.Select(t => PathUtil.Key(t.Path)).ToHashSet();
        foreach (var e in trackEntries.Where(e => !keptEntries.Contains(e)))
        {
            var full = Path.Combine(target, e.DestPath);
            var size = File.Exists(full) ? new FileInfo(full).Length : 0;
            items.Add(new PlanItem
            {
                Action = PlanAction.Delete, Existing = e, DestPath = e.DestPath, ExistingSize = size,
                Reason = !libraryKeys.Contains(e.MasterKey) ? "Master no longer in the library" : "No longer selected",
            });
        }

        var (free, total) = (storage ?? new DriveStorageInfo()).Get(destinationRoot);
        return new SyncPlan { Preset = preset, TargetDir = target, Items = items, Manifest = manifest, FreeBytes = free, TotalBytes = total };
    }

    /// <summary>Converted files: duration × typical FLAC bitrate for the target format. Copies: the master's size.</summary>
    public static long Estimate(Track t, FileDecision d)
    {
        if (d.Action == FileAction.Copy) return t.Size;
        double seconds = t.DurationMs / 1000.0;
        const double flacRatio = 0.62; // typical FLAC compression of music
        double bytes = seconds * d.OutSampleRate * d.OutBitDepth * 2 / 8.0 * flacRatio;
        return (long)Math.Min(bytes, Math.Max(t.Size, 1)) + 64 * 1024; // never more than the source, plus room for art/tags
    }

    private static bool IsForeign(string target, string rel, HashSet<string> owned) =>
        !owned.Contains(SyncStore.DestKey(rel)) && File.Exists(Path.Combine(target, rel));

    private static string WithSuffix(string rel, int n)
    {
        var dir = Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(rel);
        var ext = Path.GetExtension(rel);
        var file = $"{name} ({n}){ext}";
        return string.IsNullOrEmpty(dir) ? file : $"{dir}/{file}";
    }
}
