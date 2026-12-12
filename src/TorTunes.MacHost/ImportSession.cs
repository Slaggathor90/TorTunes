using System.Text.Json;
using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Shared;
using TorTunes.Sync.Import;

namespace TorTunes.MacHost;

/// <summary>
/// One Import to Library in progress: the songs read from the picked folders, a plan made from the person's choices,
/// and the run. The steps are the Windows dialog's (Source, Tags, Options); the engine parts are shared (ImportPlanner,
/// ImportOperations). Events go to the app as they happen.
/// </summary>
public sealed class ImportSession(Bridge bridge, LibraryService library, ImportOperations operations)
{
    public sealed record SongDto(int Ref, string Title, int TrackNo, string Format);
    public sealed record AlbumDto(string Key, string Title, string Artist, int Year, string Genre, IReadOnlyList<SongDto> Songs);
    public sealed record Options(string Mode, string Quality, string LibraryRoot, bool RecycleOriginals, bool WriteFolderCover,
        IReadOnlyList<int> Excluded, IReadOnlyList<string> SkipConvert, IReadOnlyList<AlbumEdit> Edits);
    public sealed record AlbumEdit(string Key, string? Artist, string? Album, int? Year, string? Genre);

    private readonly Bridge _bridge = bridge; // the nested progress class can only reach fields
    private CancellationTokenSource? _scan;
    private List<Track> _sources = [];
    private List<string> _picked = [];
    private readonly Dictionary<string, TagChanges> _found = []; // what Look Up Online found, by PathUtil.Key; nothing is written to the originals
    private bool _foundFolderCover;
    private int _hashed;
    private Task _hashing = Task.CompletedTask;
    private Action? _stopRun;

    /// <summary>Reads the songs in these files and folders; progress and the result come as events.</summary>
    public void Scan(IReadOnlyList<string> paths)
    {
        _scan?.Cancel();
        var cts = _scan = new CancellationTokenSource();
        _picked = paths.ToList();
        _sources = [];
        _ = Task.Run(() => ScanAsync(paths, cts.Token));
    }

    public IReadOnlyList<Track> Sources() => _sources;

    /// <summary>Takes over what Look Up Online collected. Returns the songs' new titles and numbers and each album's found fields, for the Tags step to show.</summary>
    public object UseLookup(string token)
    {
        (List<(Track Track, TagChanges Changes)> Edits, bool? FolderCover) got;
        lock (LookupMethods.Collected) if (!LookupMethods.Collected.Remove(token, out got)) throw new ArgumentException("That lookup is no longer available.");
        var songs = new List<object>();
        var albums = new Dictionary<string, object>();
        foreach (var (t, c) in got.Edits)
        {
            var key = PathUtil.Key(t.Path);
            _found[key] = _found.TryGetValue(key, out var old) ? old.MergedWith(c) : c;
            var shown = _found[key].ApplyTo(t);
            songs.Add(new { @ref = (int)t.Id, title = shown.DisplayTitle, trackNo = shown.TrackNo });
            albums.TryAdd(Grouping.AlbumKey(t), new
            {
                key = Grouping.AlbumKey(t), artist = c.AlbumArtist ?? "", album = c.Album ?? "", year = c.Year > 0 ? c.Year : null, genre = c.Genre ?? "",
            });
        }
        _foundFolderCover |= got.FolderCover == true;
        return new { count = got.Edits.Count, songs, albums = albums.Values };
    }

    public void Cancel() { _scan?.Cancel(); _stopRun?.Invoke(); }

    private async Task ScanAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        try
        {
            bridge.Emit("import.scan", new { stage = "looking", done = 0, total = 0 });
            var files = ImportPlanner.FindAudio(paths);
            var list = new List<Track>();
            int bad = 0;
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i % 20 == 0) bridge.Emit("import.scan", new { stage = "reading", done = i, total = files.Count });
                try { list.Add(TagReader.Read(files[i], hashAudio: false)); } // hashed afterwards, in the background
                catch (Exception) { bad++; }
            }
            for (int i = 0; i < list.Count; i++) list[i].Id = i; // the number the app and Look Up Online use for a song
            _sources = list;
            _found.Clear(); _foundFolderCover = false;
            _hashed = 0;
            var albums = Grouping.Albums(list).Select(a => new AlbumDto(a.Key, a.Title, a.Artist, a.Year, a.Genre,
                a.Tracks.Select(t => new SongDto(list.IndexOf(t), t.DisplayTitle, t.TrackNo, t.FormatLabel)).ToList())).ToList();
            bridge.Emit("import.scanned", new
            {
                songs = list.Count, bytes = list.Sum(t => t.Size), unreadable = bad, formats = Formats(list), albums,
                groups = list.GroupBy(ImportPlanner.QualityGroup).Select(g => new { name = g.Key, count = g.Count() }).OrderByDescending(g => g.count).ToList(),
            });
            if (list.Count > 0) _hashing = HashAsync(list, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ErrorLog.Log(ex); bridge.Emit("import.scanned", new { songs = 0, bytes = 0L, unreadable = 0, formats = "", albums = Array.Empty<AlbumDto>(), groups = Array.Empty<object>(), error = ex.Message }); }
    }

    /// <summary>The audio hashes (to spot songs already in the library under other tags) read whole files, so they're done in the background while the person edits tags.</summary>
    private async Task HashAsync(List<Track> tracks, CancellationToken ct)
    {
        try
        {
            await Task.Run(() => Parallel.ForEach(tracks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase),
                new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, t =>
                {
                    try { t.AudioHash = AudioHasher.Compute(t.Path); }
                    catch (Exception) { /* no hash: the duplicate check falls back to the tags */ }
                    var n = Interlocked.Increment(ref _hashed);
                    if (n % 10 == 0 || n == tracks.Count) bridge.Emit("import.hashing", new { done = n, total = tracks.Count });
                }), ct);
        }
        catch (OperationCanceledException) { }
    }

    private static string Formats(IReadOnlyList<Track> tracks) =>
        string.Join(", ", tracks.GroupBy(ImportPlanner.QualityGroup).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ({g.Count()})"));

    // ---- the plan ----

    private ImportPlan MakePlan(Options o)
    {
        var excluded = o.Excluded.ToHashSet();
        var chosen = _sources.Where((_, i) => !excluded.Contains(i)).ToList();
        var edits = new Dictionary<string, TagChanges>();
        var byAlbum = o.Edits.ToDictionary(e => e.Key);
        foreach (var t in chosen)
        {
            var key = PathUtil.Key(t.Path);
            var c = new TagChanges();
            if (byAlbum.TryGetValue(Grouping.AlbumKey(t), out var e)) c = new TagChanges { AlbumArtist = e.Artist, Album = e.Album, Year = e.Year, Genre = e.Genre };
            if (_found.TryGetValue(key, out var f)) c = f.MergedWith(c); // typed album fields on top of the found tags
            if (!c.IsEmpty) edits[key] = c;
        }
        var roots = library.Roots.GetAll().Select(r => r.Path).ToList();
        return ImportPlanner.Plan(chosen, o.LibraryRoot, o.Mode == "convert" ? ImportMode.Convert : ImportMode.Copy,
            o.Quality switch { "max24x96" => ImportQuality.Max24x96, "max16x44" => ImportQuality.Max16x44, _ => ImportQuality.Original },
            library.AllTracks, roots, edits: edits, writeFolderCover: o.WriteFolderCover || _foundFolderCover, skipConvertGroups: o.SkipConvert.ToHashSet());
    }

    public object Plan(Options o)
    {
        var plan = MakePlan(o);
        var skipped = plan.Items.Where(i => i.Skipped).ToList();
        var first = plan.ToImport.FirstOrDefault();
        return new
        {
            songs = plan.ToImport.Count(), bytes = plan.EstimatedBytes, root = plan.LibraryRoot,
            converted = plan.ToImport.Count(i => i.Decision?.Action == TorTunes.Sync.FileAction.Convert),
            duplicates = skipped.Count(i => i.SkipReason!.StartsWith("Same song", StringComparison.Ordinal)),
            alreadyInLibrary = skipped.Count(i => !i.SkipReason!.StartsWith("Same song", StringComparison.Ordinal)),
            example = first?.DestRelPath, needsFfmpeg = plan.NeedsFfmpeg, ffmpegFound = FfmpegLocator.Find() != null,
            ffmpegProblem = plan.NeedsFfmpeg && FfmpegLocator.Find() == null ? "Converting needs ffmpeg. Get it in Settings > Tools." : null,
            hashing = new { done = _hashed, total = _sources.Count, finished = _sources.Count == 0 || _hashed >= _sources.Count },
        };
    }

    // ---- the run ----

    public Task Run(Options o)
    {
        var plan = MakePlan(o);
        if (!plan.ToImport.Any()) throw new InvalidOperationException("There is nothing to import.");
        var ffmpeg = plan.NeedsFfmpeg ? FfmpegLocator.Find() ?? throw new InvalidOperationException("Converting needs ffmpeg. Get it in Settings > Tools.") : null;
        _ = operations.RunAsync(new ImportRequest(plan, ffmpeg, o.RecycleOriginals, _picked), new Card(this));
        return Task.CompletedTask;
    }

    private sealed class Card(ImportSession owner) : IImportProgress
    {
        public void Start(int total, Action stop) { owner._stopRun = stop; owner._bridge.Emit("import.started", new { total }); }
        public void Report(ImportProgress p) => owner._bridge.Emit("import.progress",
            new { done = p.Done, total = p.Total, current = p.CurrentFile, remaining = p.Remaining?.TotalSeconds, bytesPerSecond = p.BytesPerSecond });
        public void Status(string text) => owner._bridge.Emit("import.status", new { text });
        public void Finish(string title, string message, IReadOnlyList<string> failures) { owner._stopRun = null; owner._bridge.Emit("import.finished", new { title, message, failures }); }
    }

    public static Options ReadOptions(JsonElement args) => JsonSerializer.Deserialize<Options>(args.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new ArgumentException("Missing options.");
}
