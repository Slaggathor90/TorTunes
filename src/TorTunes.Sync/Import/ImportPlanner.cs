using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Import;

/// <summary>How imported songs go into the library folder.</summary>
public enum ImportMode
{
    /// <summary>Copied byte for byte.</summary>
    Copy,
    /// <summary>Lossless files become FLAC (optionally capped); lossy files are still copied as they are.</summary>
    Convert,
}

/// <summary>Quality cap when converting. Never raises anything, only lowers what's above the cap.</summary>
public enum ImportQuality
{
    Original,
    Max24x96,
    Max16x44,
}

public sealed class ImportItem
{
    /// <summary>The file being imported (read-only: never written).</summary>
    public required Track Source { get; init; }
    /// <summary>Where it goes, relative to the library folder, '/' separators.</summary>
    public string DestRelPath { get; set; } = "";
    public FileDecision? Decision { get; init; }
    /// <summary>Tag clean-up to write into the copy (never into the original). Null: keep the tags as they are.</summary>
    public TagChanges? Changes { get; init; }
    public long EstimatedSize { get; init; }
    /// <summary>Set when the file won't be imported (already in the library, duplicate in the import).</summary>
    public string? SkipReason { get; init; }
    public bool Skipped => SkipReason != null;
}

public sealed class ImportPlan
{
    public required string LibraryRoot { get; init; }
    public required ImportMode Mode { get; init; }
    public required IReadOnlyList<ImportItem> Items { get; init; }
    /// <summary>Also save the cleaned-up cover as cover.jpg in each new album folder.</summary>
    public bool WriteFolderCover { get; init; }
    public IEnumerable<ImportItem> ToImport => Items.Where(i => !i.Skipped);
    public int SkippedCount => Items.Count(i => i.Skipped);
    public long EstimatedBytes => ToImport.Sum(i => i.EstimatedSize);
    public bool NeedsFfmpeg => ToImport.Any(i => i.Decision?.Action == FileAction.Convert);
}

/// <summary>
/// Decides where imported songs go in the library folder and whether they're copied or converted. Pure logic, no
/// file writes. Names follow "Artist/Year Album/01 Title.ext" (e.g. "Karnivool/2026 In Verses/01 Ghost.flac").
/// </summary>
public static class ImportPlanner
{
    public const string Pattern = "{AlbumArtist}/{Year} {Album}/{Disc-}{Track:00} {Title}.{ext}";

    /// <summary>Every supported audio file in these files and folders (folders searched with subfolders).</summary>
    public static List<string> FindAudio(IEnumerable<string> paths)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            IEnumerable<string> files = Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                : File.Exists(p) ? [p] : [];
            foreach (var f in files)
                if (TagReader.IsSupported(f) && seen.Add(PathUtil.Normalize(f))) found.Add(PathUtil.Normalize(f));
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    public static ConversionProfile Profile(ImportQuality q) => new()
    {
        TargetFormat = AudioCodec.Flac,
        // "Original" still caps at 24-bit: FLAC tops out there in practice. Rates are never raised, so a huge cap is safe.
        MaxBitDepth = q == ImportQuality.Max16x44 ? 16 : 24,
        MaxSampleRate = q switch { ImportQuality.Max16x44 => 44100, ImportQuality.Max24x96 => 96000, _ => 768000 },
        // Only FLAC stays as it is; WAV, AIFF and ALAC become FLAC. Lossy formats are always copied (rule 1).
        PassThrough = [AudioCodec.Flac],
    };

    /// <param name="sources">The files being imported, read with <see cref="TagReader.Read"/>.</param>
    /// <param name="library">Every song already in the library (for "already there" checks).</param>
    /// <param name="libraryRoots">All library folders: files already inside one are already in the library.</param>
    /// <param name="exists">Whether a file already exists at a full path (the disk, or a fake in tests).</param>
    /// <param name="edits">Tag clean-up per source file (by <see cref="PathUtil.Key"/>): names come from the edited tags.</param>
    /// <param name="skipConvertGroups">In Convert mode: quality groups (see <see cref="QualityGroup"/>) to copy as they are instead.</param>
    public static ImportPlan Plan(IReadOnlyList<Track> sources, string libraryRoot, ImportMode mode, ImportQuality quality,
        IReadOnlyList<Track> library, IReadOnlyList<string> libraryRoots, Func<string, bool>? exists = null,
        IReadOnlyDictionary<string, TagChanges>? edits = null, bool writeFolderCover = false,
        IReadOnlySet<string>? skipConvertGroups = null)
    {
        exists ??= File.Exists;
        TagChanges? EditOf(Track t) => edits != null && edits.TryGetValue(PathUtil.Key(t.Path), out var c) && !c.IsEmpty ? c : null;
        Track Named(Track t) => EditOf(t)?.ApplyTo(t) ?? t;
        var profile = Profile(quality);
        var libraryAudio = library.Where(t => t.AudioHash.Length > 0)
            .GroupBy(t => t.AudioHash).ToDictionary(g => g.Key, g => g.First());
        var seenAudio = new Dictionary<string, Track>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var multiDisc = MultiDiscAlbums(sources.Select(Named));
        var items = new List<ImportItem>();

        foreach (var t in sources)
        {
            string? skip = null;
            if (libraryRoots.Any(r => PathUtil.IsSameOrInside(t.Path, r)))
                skip = "Already in a library folder";
            else if (t.AudioHash.Length > 0 && libraryAudio.TryGetValue(t.AudioHash, out var same))
                skip = $"Already in your library ({same.RelPath})";
            else if (t.AudioHash.Length > 0 && seenAudio.TryGetValue(t.AudioHash, out var twin))
                skip = $"Same song as {Path.GetFileName(twin.Path)} in this import";
            if (skip != null)
            {
                items.Add(new ImportItem { Source = t, SkipReason = skip });
                continue;
            }
            if (t.AudioHash.Length > 0) seenAudio[t.AudioHash] = t;

            var convert = mode == ImportMode.Convert && skipConvertGroups?.Contains(QualityGroup(t)) != true;
            var decision = convert
                ? ConversionRules.Decide(t, profile)
                : new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, Path.GetExtension(t.Path).ToLowerInvariant(), "Copied as-is");
            var named = Named(t);
            var rel = Unique(RelPathFor(named, decision.OutExtension, multiDisc.Contains(Grouping.AlbumKey(named))), libraryRoot, taken, exists);
            items.Add(new ImportItem
            {
                Source = t,
                DestRelPath = rel,
                Decision = decision,
                Changes = EditOf(t),
                EstimatedSize = decision.Action == FileAction.Copy ? t.Size : SyncPlanner.Estimate(t, decision),
            });
        }
        return new ImportPlan { LibraryRoot = libraryRoot, Mode = mode, Items = items, WriteFolderCover = writeFolderCover };
    }

    /// <summary>
    /// The quality group a file belongs to for "convert only these": "FLAC 24/192", "WAV 16/44.1". Lossy files share
    /// their codec's group ("MP3"); they're never converted anyway.
    /// </summary>
    public static string QualityGroup(Track t) => t.Codec.IsLossy() ? t.Codec.ToString().ToUpperInvariant() : t.FormatLabel;

    public static string RelPathFor(Track t, string extension, bool multiDisc) =>
        PathNaming.Build(Pattern, t, extension, multiDisc);

    /// <summary>Albums (by album key) whose songs span more than one disc.</summary>
    public static HashSet<string> MultiDiscAlbums(IEnumerable<Track> tracks) =>
        tracks.GroupBy(Grouping.AlbumKey)
            .Where(g => g.Any(t => t.DiscTotal > 1 || t.DiscNo > 1) || g.Select(t => t.DiscNo).Where(d => d > 0).Distinct().Count() > 1)
            .Select(g => g.Key).ToHashSet();

    /// <summary>"01 Ghost.flac", or "01 Ghost (2).flac" if that name is taken on disk or earlier in the plan.</summary>
    public static string Unique(string rel, string root, ISet<string> taken, Func<string, bool> exists)
    {
        var dot = rel.LastIndexOf('.');
        var stem = dot > 0 ? rel[..dot] : rel;
        var ext = dot > 0 ? rel[dot..] : "";
        var candidate = rel;
        for (int n = 2; taken.Contains(candidate) || exists(Full(root, candidate)); n++)
            candidate = $"{stem} ({n}){ext}";
        taken.Add(candidate);
        return candidate;
    }

    public static string Full(string root, string rel) => Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
}
