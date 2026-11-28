namespace TorTunes.Core.Lookup;

/// <summary>What the aligner needs to know about one of your files.</summary>
public sealed record AlignFile(int Index, int Disc, int TrackNo, string Title, long DurationMs, string FileName,
    IReadOnlySet<string>? RecordingIds = null);

/// <summary>One row of the auto-tagger: a track on the found release and the file that will get its tags (either may be missing).</summary>
public sealed class AlignSlot
{
    public ReleaseTrack? Track { get; init; }
    public int? File { get; set; }
}

/// <summary>
/// Pairs your files with the tracks of a found release. In order of trust: AcoustID recording matches,
/// then disc/track numbers (if the title or length agrees), then titles, then whatever is left, in order.
/// Files with no track get rows of their own at the end. The user can fix any pairing by moving files up or down.
/// </summary>
public static class TrackAligner
{
    private const long LengthToleranceMs = 10_000;

    public static List<AlignSlot> Align(IReadOnlyList<ReleaseTrack> tracks, IReadOnlyList<AlignFile> files)
    {
        var fileFor = new int?[tracks.Count];
        var used = new HashSet<int>();
        bool singleDisc = tracks.Select(t => t.Disc).Distinct().Count() <= 1;

        void Assign(int track, AlignFile f) { fileFor[track] = f.Index; used.Add(f.Index); }
        IEnumerable<int> FreeTracks() => Enumerable.Range(0, tracks.Count).Where(i => fileFor[i] == null);
        IEnumerable<AlignFile> FreeFiles() => files.Where(f => !used.Contains(f.Index));

        // 1. AcoustID said which recording this file is.
        foreach (var f in FreeFiles().Where(f => f.RecordingIds is { Count: > 0 }).ToList())
        {
            var hit = FreeTracks().Where(i => f.RecordingIds!.Contains(tracks[i].RecordingId))
                .OrderBy(i => tracks[i].Number == f.TrackNo ? 0 : 1).Cast<int?>().FirstOrDefault();
            if (hit is int i) Assign(i, f);
        }

        // 2. Same disc and track number, and the title or length agrees.
        foreach (var f in FreeFiles().Where(f => f.TrackNo > 0).ToList())
        {
            var disc = singleDisc ? tracks.FirstOrDefault()?.Disc ?? 1 : Math.Max(1, f.Disc);
            var hit = FreeTracks().Where(i => tracks[i].Disc == disc && tracks[i].Number == f.TrackNo).Cast<int?>().FirstOrDefault();
            if (hit is int i && (string.IsNullOrWhiteSpace(f.Title) || LookupText.SameTitle(f.Title, tracks[i].Title) || CloseLength(f, tracks[i])))
                Assign(i, f);
        }

        // 3. Same title.
        foreach (var f in FreeFiles().Where(f => !string.IsNullOrWhiteSpace(f.Title)).ToList())
        {
            var hit = FreeTracks().Where(i => LookupText.SameTitle(f.Title, tracks[i].Title))
                .OrderBy(i => CloseLength(f, tracks[i]) ? 0 : 1).Cast<int?>().FirstOrDefault();
            if (hit is int i) Assign(i, f);
        }

        // 4. The rest, in order.
        var rest = new Queue<AlignFile>(Sorted(FreeFiles()));
        foreach (var i in FreeTracks().ToList())
        {
            if (rest.Count == 0) break;
            Assign(i, rest.Dequeue());
        }

        var slots = tracks.Select((t, i) => new AlignSlot { Track = t, File = fileFor[i] }).ToList();
        slots.AddRange(rest.Select(f => new AlignSlot { File = f.Index }));
        return slots;
    }

    private static bool CloseLength(AlignFile f, ReleaseTrack t) =>
        f.DurationMs > 0 && t.LengthMs > 0 && Math.Abs(f.DurationMs - t.LengthMs) <= LengthToleranceMs;

    private static IEnumerable<AlignFile> Sorted(IEnumerable<AlignFile> files) => files
        .OrderBy(f => Math.Max(1, f.Disc))
        .ThenBy(f => f.TrackNo > 0 ? f.TrackNo : int.MaxValue)
        .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Moves the file in row <paramref name="index"/> one row up (delta -1) or down (+1), swapping with whatever file is
    /// there. Moving down past the last row adds an empty row. Returns the row the file is now in.
    /// </summary>
    public static int MoveFile(List<AlignSlot> slots, int index, int delta)
    {
        if (index < 0 || index >= slots.Count || slots[index].File == null) return index;
        var target = index + delta;
        if (target < 0) return index;
        if (target >= slots.Count) slots.Add(new AlignSlot());
        (slots[index].File, slots[target].File) = (slots[target].File, slots[index].File);
        // Drop empty rows at the end that have neither a track nor a file.
        for (int i = slots.Count - 1; i >= 0 && slots[i].Track == null && slots[i].File == null; i--)
            slots.RemoveAt(i);
        return target;
    }
}
