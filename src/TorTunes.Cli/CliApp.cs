using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.Cli;

public static class CliApp
{
    private const string Usage = """
        tortunes-sync — TorTunes command line

        Sync:
          --preset <name> [--dry-run] [--verbose]
                                      Sync a preset (or with --dry-run, only show what would happen)

        Presets:
          preset list                 Show presets
          preset add --name <name> --dest <folder> [options]
              --subfolder <path>      Folder on the destination the preset owns (default: Music)
              --volume                Follow the drive by volume serial (for SD cards whose letter changes)
              --all                   Select the whole library
              --artist <name>         Select an artist (repeatable)
              --album "<artist>|<album>"  Select an album (repeatable)
              --max-bits 16|24        Max bit depth (default 24)
              --max-rate <hz>         Max sample rate: 44100, 48000, 88200, 96000 (default 96000)
              --cover-resize <px>     Resize cover art in copies to at most this size
              --no-player-files       Don't write the TorTunes player files (library.json, covers, favorites)
          preset remove <name>        Delete a preset (files on the destination are left alone)

        Library:
          library add <folder>        Add a library folder
          library scan [--force]      Scan all library folders
          library list                Show folders and track count

        Options:
          --db <file>                 Use this library database (default: %LOCALAPPDATA%\TorTunes\library.db)
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var list = args.ToList();
        var dbPath = TakeOption(list, "--db") ?? LibraryDb.DefaultPath;

        if (list.Count == 0 || list[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        try
        {
            var db = new LibraryDb(dbPath);
            if (list.Contains("--preset")) return await SyncCommand(db, list);
            return list[0] switch
            {
                "library" => await LibraryCommand(db, list.Skip(1).ToList()),
                "preset" => PresetCommand(db, list.Skip(1).ToList()),
                _ => Fail($"Unknown command '{list[0]}'.\n\n{Usage}"),
            };
        }
        catch (Exception ex) when (ex is NestedRootException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(ex.Message);
        }
    }

    // ---------------- sync ----------------

    private static async Task<int> SyncCommand(LibraryDb db, List<string> args)
    {
        var name = TakeOption(args, "--preset") ?? "";
        bool dryRun = args.Remove("--dry-run");
        bool verbose = args.Remove("--verbose") | args.Remove("-v");

        var store = new SyncStore(db);
        var preset = store.GetPreset(name);
        if (preset == null) return Fail($"No preset called \"{name}\". Presets: {string.Join(", ", store.GetPresets().Select(p => p.Name))}");

        var root = VolumeInfo.Resolve(preset.Destination);
        if (root == null)
            return Fail(preset.Destination.IsChosen ? $"Destination \"{preset.Destination.DisplayName}\" is not connected."
                : $"Preset \"{preset.Name}\" has no destination on this computer yet. Choose where to sync.");

        var library = new TrackRepository(db).GetAll();
        var playlists = new PlaylistRepository(db);
        var byId = library.ToDictionary(t => t.Id);
        var target = SyncPlanner.TargetDir(root, preset);
        var manifest = ManifestFile.LoadForSync(store, preset, target, library);
        var plan = SyncPlanner.Plan(preset, root, library, id => playlists.GetTracks(id, byId), manifest, playlistName: id => playlists.Get(id)?.Name,
            favorites: new FavoritesRepository(db).GetAll(), playlistUid: id => playlists.Get(id)?.Uid);

        PrintPlan(plan, verbose || dryRun);
        var favorites = new FavoritesRepository(db).GetAll();
        var player = PlayerFiles.Preview(plan, favorites);
        Console.WriteLine($"  TorTunes player files{(dryRun ? " (would write)" : "")}: library.json with {player.Tracks} tracks, {player.Albums} albums, " +
                          $"{player.Artists} artists, {player.Covers} covers; favorites.json with {player.Favorites} favorites" +
                          (plan.FavoritesNeedSync ? " (card and desktop differ)" : ""));
        if (!plan.Fits)
            return Fail($"Not enough space: {Bytes(-plan.ProjectedFree + SyncPlan.Margin)} more is needed. Deselect some music or free up space.");
        if (dryRun) return 0;
        if (!plan.HasChanges)
        {
            Console.WriteLine("Already in sync.");
            return 0;
        }

        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null && plan.Items.Any(i => i.NeedsConversion))
            return Fail("ffmpeg.exe is needed for conversions. Install it with: winget install Gyan.FFmpeg");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("\nStopping after the current file…");
            cts.Cancel();
        };
        var engine = new SyncEngine(store, new Converter(ffmpeg ?? "ffmpeg.exe"));
        var progress = new Progress<SyncProgress>(p =>
        {
            if (p.Event == null) return;
            var e = p.Event;
            var mark = e.Status switch { FileStatus.Started => "  ", FileStatus.Done => "✓ ", FileStatus.Failed => "✗ ", _ => "  " };
            if (e.Status == FileStatus.Started && !verbose) return;
            var left = p.Remaining is { } r && e.Status != FileStatus.Started ? $"  ({SyncEta.Describe(r).ToLowerInvariant()})" : "";
            Console.WriteLine($"{mark}[{p.Done}/{p.Total}] {e.Activity}: {e.Item.DestPath}{(e.Error != null ? " — " + e.Error : "")}{left}");
        });
        var result = await engine.RunAsync(plan, progress, cts.Token);
        Console.WriteLine(result.Summary);
        Console.WriteLine($"Log: {result.LogPath}");
        return result.Failed > 0 ? 2 : 0;
    }

    private static void PrintPlan(SyncPlan plan, bool details)
    {
        Console.WriteLine($"Preset \"{plan.Preset.Name}\" → {plan.TargetDir}");
        Console.WriteLine($"  Add {plan.Count(PlanAction.Add)}, replace {plan.Count(PlanAction.Replace)}, update tags {plan.Count(PlanAction.UpdateTags)}, " +
                          $"move {plan.Count(PlanAction.Move)}, repair {plan.Count(PlanAction.Repair)}, delete {plan.Count(PlanAction.Delete)}, " +
                          $"unchanged {plan.Count(PlanAction.Unchanged)}");
        Console.WriteLine($"  Storage: other {Bytes(plan.OtherBytes)}, synced {Bytes(plan.SyncedBytes)}, to add ~{Bytes(plan.ToAddBytes)}, " +
                          $"to remove {Bytes(plan.ToRemoveBytes)}, free after ~{Bytes(plan.ProjectedFree)} of {Bytes(plan.TotalBytes)}");
        if (!details) return;
        foreach (var i in plan.Items.Where(i => i.Action != PlanAction.Unchanged).OrderBy(i => i.Action).ThenBy(i => i.DestPath))
        {
            var how = i.Action switch
            {
                PlanAction.Add or PlanAction.Replace or PlanAction.Repair when i.Decision?.Action == FileAction.Convert =>
                    $"convert {i.Track!.FormatLabel} → {i.Decision.Label}",
                PlanAction.Add or PlanAction.Replace or PlanAction.Repair => "copy",
                PlanAction.Move => $"from {i.Existing!.DestPath}",
                _ => "",
            };
            Console.WriteLine($"  {i.Action,-10} {i.DestPath}  {how}{(i.Reason.Length > 0 ? $"  ({i.Reason})" : "")}");
        }
    }

    // ---------------- presets ----------------

    private static int PresetCommand(LibraryDb db, List<string> args)
    {
        var store = new SyncStore(db);
        switch (args.FirstOrDefault())
        {
            case "list":
                foreach (var p in store.GetPresets())
                {
                    var root = VolumeInfo.Resolve(p.Destination);
                    Console.WriteLine($"{p.Name}  →  {p.Destination.DisplayName}{(root == null ? " (not connected)" : $" ({root})")}  " +
                                      $"[max {p.Profile.MaxBitDepth}/{p.Profile.MaxSampleRate / 1000.0:0.#}]");
                }
                return 0;
            case "add":
                var name = TakeOption(args, "--name") ?? throw new ArgumentException("--name is required");
                var dest = TakeOption(args, "--dest") ?? throw new ArgumentException("--dest is required");
                var preset = store.GetPreset(name) ?? new Preset();
                preset.Name = name;
                preset.Destination = VolumeInfo.ForFolder(dest, preferVolume: args.Remove("--volume"));
                preset.TargetSubfolder = TakeOption(args, "--subfolder") ?? preset.TargetSubfolder;
                if (args.Remove("--all")) preset.Selection.All = true;
                if (args.Remove("--no-player-files")) preset.WritePlayerFiles = false;
                while (TakeOption(args, "--artist") is { } a) preset.Selection.Artists.Add(a);
                while (TakeOption(args, "--album") is { } al)
                {
                    var parts = al.Split('|', 2);
                    if (parts.Length != 2) throw new ArgumentException("--album must look like \"Artist|Album\"");
                    preset.Selection.Albums.Add(Grouping.AlbumKey(new Track { AlbumArtist = parts[0], Album = parts[1] }));
                }
                if (TakeOption(args, "--max-bits") is { } bits)
                {
                    var b = int.Parse(bits);
                    if (!ConversionProfile.AllowedBitDepths.Contains(b)) throw new ArgumentException("--max-bits must be 16 or 24");
                    preset.Profile.MaxBitDepth = b;
                }
                if (TakeOption(args, "--max-rate") is { } rate)
                {
                    var r = int.Parse(rate);
                    if (!ConversionProfile.AllowedSampleRates.Contains(r)) throw new ArgumentException("--max-rate must be 44100, 48000, 88200 or 96000");
                    preset.Profile.MaxSampleRate = r;
                }
                if (TakeOption(args, "--cover-resize") is { } px)
                {
                    preset.CoverMode = CoverMode.Resize;
                    preset.CoverMaxPx = int.Parse(px);
                }
                store.SavePreset(preset);
                Console.WriteLine($"Saved preset \"{preset.Name}\" → {preset.Destination.DisplayName}");
                return 0;
            case "remove" when args.Count >= 2:
                var del = store.GetPreset(args[1]) ?? throw new ArgumentException($"No preset called \"{args[1]}\"");
                store.DeletePreset(del.Id);
                Console.WriteLine($"Deleted preset \"{del.Name}\". Files on the destination were not touched.");
                return 0;
            default:
                return Fail(Usage);
        }
    }

    // ---------------- library ----------------

    private static async Task<int> LibraryCommand(LibraryDb db, List<string> args)
    {
        var roots = new RootRepository(db);
        switch (args.FirstOrDefault())
        {
            case "add" when args.Count >= 2:
                var r = roots.Add(args[1]);
                Console.WriteLine($"Library folder: {r.Path}");
                return 0;
            case "scan":
                var scanner = new LibraryScanner(db);
                var progress = new Progress<ScanProgress>(p => { if (p.Total > 0) Console.Write($"\rScanning {p.Processed}/{p.Total}   "); });
                var res = await scanner.ScanAllAsync(progress, force: args.Contains("--force"));
                Console.WriteLine($"\rAdded {res.Added}, updated {res.Updated}, removed {res.Removed}, unchanged {res.Unchanged}.");
                foreach (var (path, error) in res.Errors) Console.Error.WriteLine($"  ! {path}: {error}");
                return res.Errors.Count == 0 ? 0 : 2;
            case "list":
                foreach (var root in roots.GetAll()) Console.WriteLine(root.Path);
                Console.WriteLine($"{new TrackRepository(db).Count()} tracks");
                return 0;
            default:
                return Fail(Usage);
        }
    }

    // ---------------- helpers ----------------

    internal static string? TakeOption(List<string> args, string name)
    {
        var i = args.IndexOf(name);
        if (i < 0 || i + 1 >= args.Count) return null;
        var v = args[i + 1];
        args.RemoveRange(i, 2);
        return v;
    }

    internal static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string Bytes(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = Math.Abs(b);
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return (b < 0 ? "-" : "") + (i == 0 ? $"{v:0} {u[i]}" : $"{v:0.0} {u[i]}");
    }
}
