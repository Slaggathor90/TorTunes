using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Core.Tests;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>
/// End-to-end tests of SPEC §7.4 against throwaway folders (never a real card): change detection,
/// safety rules, manifest and resume.
/// </summary>
public class SyncEngineTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;
    private readonly string _dest;
    private LibraryDb _db;
    private LibraryScanner _scanner;
    private TrackRepository _tracks;
    private SyncStore _store;
    private readonly Preset _preset;

    // Library: hi-res FLAC (converted under 16/48), CD FLAC (copied), MP3 (copied), WAV (converted to FLAC).
    private string HiRes => Path.Combine(_lib, "Aurora", "Snow", "01 hires.flac");
    private string Cd => Path.Combine(_lib, "Aurora", "Snow", "02 cd.flac");
    private string Mp3 => Path.Combine(_lib, "Mina", "Trains", "01 lossy.mp3");
    private string Wav => Path.Combine(_lib, "Mina", "Trains", "02 pcm.wav");

    public SyncEngineTests()
    {
        _lib = _dir.Sub("Music");
        _dest = _dir.Sub("Card");
        Directory.CreateDirectory(_dest);
        var cover = TestAudio.MakePng(_dir.Path, 800, "teal");

        TestAudio.Make(HiRes, "flac", 96000, 24, 440, 1.5);
        TestAudio.Make(Cd, "flac", 44100, 16, 550, 1.0);
        TestAudio.Make(Mp3, "mp3", 44100, 16, 660, 1.0);
        TestAudio.Make(Wav, "wav", 44100, 16, 770, 1.0);
        Tag(HiRes, "Hi Res", "Aurora", "Snow", 1, cover);
        Tag(Cd, "CD", "Aurora", "Snow", 2, cover);
        Tag(Mp3, "Lossy", "Mina", "Trains", 1, cover);
        Tag(Wav, "PCM", "Mina", "Trains", 2, null);

        (_db, _scanner, _tracks, _store) = OpenDb("db1");
        _preset = new Preset
        {
            Name = "Test card",
            Destination = new Destination { Kind = DestinationKind.Folder, FolderPath = _dest },
            Selection = new Selection { All = true },
            Profile = new ConversionProfile { MaxBitDepth = 16, MaxSampleRate = 48000 },
        };
        _store.SavePreset(_preset);
    }

    public void Dispose() => _dir.Dispose();

    private (LibraryDb, LibraryScanner, TrackRepository, SyncStore) OpenDb(string name)
    {
        var db = new LibraryDb(_dir.Sub(name, "library.db"));
        new RootRepository(db).Add(_lib);
        var scanner = new LibraryScanner(db);
        scanner.ScanAllAsync().GetAwaiter().GetResult();
        return (db, scanner, new TrackRepository(db), new SyncStore(db));
    }

    private static void Tag(string path, string title, string artist, string album, int track, byte[]? cover) =>
        TestAudio.SetTags(path, t =>
        {
            t.Title = title; t.Performers = [artist]; t.AlbumArtists = [artist]; t.Album = album; t.Track = (uint)track; t.Year = 2020;
        }, cover);

    private string Target => Path.Combine(_dest, "Music");

    private SyncPlan Plan(IStorageInfo? storage = null)
    {
        var lib = _tracks.GetAll();
        var byId = lib.ToDictionary(t => t.Id);
        var playlists = new PlaylistRepository(_db);
        var manifest = ManifestFile.LoadForSync(_store, _preset, SyncPlanner.TargetDir(_dest, _preset), lib);
        return SyncPlanner.Plan(_preset, _dest, lib, id => playlists.GetTracks(id, byId), manifest, storage ?? new BigDisk(),
            favorites: new FavoritesRepository(_db).GetAll(),
            playlistName: id => playlists.Get(id)?.Name);
    }

    private SyncEngine Engine(string? ffmpeg = null) =>
        new(_store, new Converter(ffmpeg ?? FfmpegLocator.Require()), _dir.Sub("work"), _dir.Sub("logs")) { ManifestFlushInterval = TimeSpan.Zero };

    private async Task<SyncResult> Sync(string? ffmpeg = null, CancellationToken ct = default, IProgress<SyncProgress>? progress = null)
    {
        var r = await Engine(ffmpeg).RunAsync(Plan(), progress, ct);
        Assert.True(r.Failed == 0, File.ReadAllText(r.LogPath));
        return r;
    }

    private sealed class BigDisk : IStorageInfo
    {
        public (long Free, long Total) Get(string path) => (100L << 30, 128L << 30);
    }

    private sealed class TinyDisk : IStorageInfo
    {
        public (long Free, long Total) Get(string path) => (1L << 20, 2L << 30);
    }

    private static string DestFile(string target, string rel) => Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));

    // ---------------------------------------------------------------

    [Fact]
    public async Task First_sync_copies_and_converts_per_the_rules()
    {
        var r = await Sync();
        Assert.Equal(4, r.Added);
        Assert.Equal(0, r.Failed);

        var hires = TagReader.Read(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.flac"));
        Assert.Equal(AudioCodec.Flac, hires.Codec);
        Assert.Equal(16, hires.BitDepth);
        Assert.Equal(48000, hires.SampleRate);
        Assert.Equal("Hi Res", hires.Title);
        Assert.Equal("Aurora", hires.Artist);
        Assert.Equal("Snow", hires.Album);
        Assert.Equal(1, hires.TrackNo);
        Assert.True(hires.HasCover);

        // Copies are byte-identical to the masters.
        Assert.Equal(File.ReadAllBytes(Cd), File.ReadAllBytes(DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac")));
        Assert.Equal(File.ReadAllBytes(Mp3), File.ReadAllBytes(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3")));

        // WAV isn't a pass-through format: converted to FLAC at the same quality, tags written by the app.
        var pcm = TagReader.Read(DestFile(Target, "Mina/Trains (2020)/02 - PCM.flac"));
        Assert.Equal((AudioCodec.Flac, 16, 44100, "PCM"), (pcm.Codec, pcm.BitDepth, pcm.SampleRate, pcm.Title));

        // Manifest on the destination and in the DB.
        Assert.True(File.Exists(Path.Combine(Target, ".tortunes", "manifest.json")));
        Assert.Equal(4, _store.GetManifest(_preset.Id).Count(e => e.Kind == EntryKind.Track));
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Sync_never_modifies_masters()
    {
        var files = Directory.GetFiles(_lib, "*", SearchOption.AllDirectories);
        var before = files.ToDictionary(f => f, f => (File.GetLastWriteTimeUtc(f), File.ReadAllBytes(f)));
        await Sync();
        _preset.Selection = new Selection();
        await Sync(); // deletes everything on the card
        foreach (var f in files)
        {
            Assert.Equal(before[f].Item1, File.GetLastWriteTimeUtc(f));
            Assert.Equal(before[f].Item2, File.ReadAllBytes(f));
        }
    }

    [Fact]
    public async Task Tag_only_change_updates_tags_without_reconverting()
    {
        await Sync();
        var edits = new TagEditService(_scanner);
        var hires = _tracks.GetByPath(HiRes)!;
        await edits.ApplyAsync([hires], new TagChanges { Title = "Hi Res (Remastered)", Comment = "new" });

        var plan = Plan();
        var item = plan.Items.Single(i => i.Track?.Path == PathUtil.Normalize(HiRes));
        Assert.Equal(PlanAction.UpdateTags, item.Action);
        Assert.Equal(1, plan.Items.Count(i => i.Action != PlanAction.Unchanged));

        // A broken ffmpeg path proves no conversion happens.
        var r = await Engine(ffmpeg: @"C:\nonexistent\ffmpeg.exe").RunAsync(plan);
        Assert.Equal(1, r.TagUpdates);
        Assert.Equal(0, r.Failed);
        var copy = TagReader.Read(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res (Remastered).flac"));
        Assert.Equal("Hi Res (Remastered)", copy.Title);
        Assert.Equal((16, 48000), (copy.BitDepth, copy.SampleRate));
        Assert.False(File.Exists(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.flac"))); // old name removed
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Tag_only_change_edits_the_copy_in_place()
    {
        await Sync();
        var copyPath = DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac");
        var marker = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(copyPath, marker); // a rewritten file would get a new creation time

        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Cd)!], new TagChanges { Comment = "in place", Genre = "Folk" });
        var plan = Plan();
        Assert.Equal(PlanAction.UpdateTags, plan.Items.Single(i => i.Track?.Path == PathUtil.Normalize(Cd)).Action);
        var r = await Engine().RunAsync(plan);

        Assert.Equal((1, 0), (r.TagUpdates, r.Failed));
        Assert.Equal(marker, File.GetCreationTimeUtc(copyPath));
        var copy = TagReader.Read(copyPath);
        Assert.Equal(("in place", "Folk"), (copy.Comment, copy.Genre));
        Assert.Equal(_tracks.GetByPath(Cd)!.AudioHash, copy.AudioHash); // audio untouched
        Assert.Empty(Directory.GetFiles(Target, SyncEngine.TempPrefix + "*", SearchOption.AllDirectories));
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Tag_only_rename_keeps_the_copy_and_leaves_no_stray_files()
    {
        await Sync();
        var before = Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Length;
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Mp3)!], new TagChanges { Title = "Lossy (Live)" });

        var r = await Engine().RunAsync(Plan());

        Assert.Equal((1, 0), (r.TagUpdates, r.Failed));
        Assert.False(File.Exists(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3")));
        Assert.Equal("Lossy (Live)", TagReader.Read(DestFile(Target, "Mina/Trains (2020)/01 - Lossy (Live).mp3")).Title);
        Assert.Equal(before, Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Length);
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Interrupted_tag_edit_is_repaired_on_the_next_sync()
    {
        await Sync();
        // Simulate a card pulled mid-edit: the entry is marked as being edited and the copy's header is damaged,
        // with the file size unchanged (the case a size check alone would miss).
        var entry = _store.GetManifest(_preset.Id).Single(e => e.DestPath.EndsWith("02 - CD.flac"));
        var copyPath = DestFile(Target, entry.DestPath);
        using (var fs = new FileStream(copyPath, FileMode.Open, FileAccess.Write)) { fs.Position = 8; fs.Write(new byte[64]); }
        entry.OutSize = ManifestEntry.EditingSize;
        _store.Upsert(_preset.Id, entry);
        ManifestFile.Set(Target, entry);

        var plan = Plan();
        var item = plan.Items.Single(i => i.Track?.Path == PathUtil.Normalize(Cd));
        Assert.Equal(PlanAction.Repair, item.Action);
        var r = await Engine().RunAsync(plan);

        Assert.Equal((1, 0), (r.Repaired, r.Failed));
        var copy = TagReader.Read(copyPath);
        Assert.Equal("CD", copy.Title);
        Assert.Equal(_tracks.GetByPath(Cd)!.AudioHash, copy.AudioHash);
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Interrupted_tag_rename_recovers_without_stray_files()
    {
        await Sync();
        var before = Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Length;
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Mp3)!], new TagChanges { Title = "Lossy (Live)" });
        // Simulate a stop between "own both names" and the rename: both names in the manifest, file still at the old one.
        var old = _store.GetManifest(_preset.Id).Single(e => e.DestPath.EndsWith("01 - Lossy.mp3"));
        var both = old.Clone();
        both.DestPath = old.DestPath.Replace("01 - Lossy.mp3", "01 - Lossy (Live).mp3");
        _store.Upsert(_preset.Id, both);
        ManifestFile.Set(Target, both);

        var r = await Engine().RunAsync(Plan());

        Assert.Equal(0, r.Failed);
        Assert.False(File.Exists(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3")));
        Assert.Equal("Lossy (Live)", TagReader.Read(DestFile(Target, "Mina/Trains (2020)/01 - Lossy (Live).mp3")).Title);
        Assert.Equal(before, Directory.GetFiles(Target, "*", SearchOption.AllDirectories).Length);
        Assert.Single(_store.GetManifest(_preset.Id), e => e.DestPath.Contains("Lossy"));
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Audio_change_re_encodes()
    {
        await Sync();
        TestAudio.Make(HiRes, "flac", 96000, 24, 880, 1.5); // new audio, same file
        Tag(HiRes, "Hi Res", "Aurora", "Snow", 1, null);
        await _scanner.ScanAllAsync();

        var plan = Plan();
        Assert.Equal(PlanAction.Replace, plan.Items.Single(i => i.Track?.Path == PathUtil.Normalize(HiRes)).Action);
        var r = await Engine().RunAsync(plan);
        Assert.Equal(1, r.Replaced);
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Profile_change_re_encodes_only_affected_files()
    {
        await Sync();
        _preset.Profile.MaxBitDepth = 24;
        _preset.Profile.MaxSampleRate = 96000;
        var plan = Plan();
        var changed = plan.Items.Where(i => i.Action != PlanAction.Unchanged).ToList();
        var only = Assert.Single(changed);
        Assert.Equal(PlanAction.Replace, only.Action);
        Assert.Equal(PathUtil.Normalize(HiRes), only.Track!.Path);
        Assert.Equal(FileAction.Copy, only.Decision!.Action); // now within limits: copied as-is

        await Engine().RunAsync(plan);
        Assert.Equal(File.ReadAllBytes(HiRes), File.ReadAllBytes(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.flac")));
    }

    [Fact]
    public async Task Deselecting_deletes_copies_and_empty_folders_but_keeps_the_target()
    {
        await Sync();
        _preset.Selection = new Selection { Artists = ["Aurora"] };
        var plan = Plan();
        Assert.Equal(2, plan.Count(PlanAction.Delete));
        var r = await Engine().RunAsync(plan);
        Assert.Equal(2, r.Deleted);
        Assert.False(Directory.Exists(Path.Combine(Target, "Mina")));
        Assert.True(Directory.Exists(Target));
        Assert.True(File.Exists(DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac")));
    }

    [Fact]
    public async Task Deleted_master_removes_its_copy()
    {
        await Sync();
        File.Delete(Mp3);
        await _scanner.ScanAllAsync();
        var plan = Plan();
        var del = Assert.Single(plan.Of(PlanAction.Delete));
        Assert.Equal("Master no longer in the library", del.Reason);
        await Engine().RunAsync(plan);
        Assert.False(File.Exists(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3")));
    }

    [Fact]
    public async Task Files_the_engine_did_not_create_are_never_touched()
    {
        // A foreign file at exactly the path a new copy wants, and another unrelated one.
        var squatter = DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(squatter)!);
        File.WriteAllText(squatter, "not ours");
        var notes = Path.Combine(Target, "notes.txt");
        File.WriteAllText(notes, "mine");

        await Sync();
        Assert.Equal("not ours", File.ReadAllText(squatter));
        Assert.True(File.Exists(DestFile(Target, "Aurora/Snow (2020)/02 - CD (2).flac")));

        _preset.Selection = new Selection(); // remove everything the preset owns
        await Sync();
        Assert.Equal("not ours", File.ReadAllText(squatter));
        Assert.Equal("mine", File.ReadAllText(notes));
        Assert.Empty(_store.GetManifest(_preset.Id));
    }

    [Fact]
    public async Task Missing_or_wrong_size_copies_are_repaired()
    {
        await Sync();
        File.Delete(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3"));
        File.WriteAllText(DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac"), "truncated");
        var plan = Plan();
        Assert.Equal(2, plan.Count(PlanAction.Repair));
        var r = await Engine().RunAsync(plan);
        Assert.Equal(2, r.Repaired);
        Assert.Equal(File.ReadAllBytes(Cd), File.ReadAllBytes(DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac")));
    }

    [Fact]
    public async Task Naming_pattern_change_moves_files_without_rewriting()
    {
        await Sync();
        var before = File.GetCreationTimeUtc(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3"));
        _preset.NamingPattern = "{AlbumArtist}/{Album}/{Track:00} {Title}.{ext}";
        var plan = Plan();
        Assert.Equal(4, plan.Count(PlanAction.Move));
        var r = await Engine().RunAsync(plan);
        Assert.Equal(4, r.Moved);
        Assert.True(File.Exists(DestFile(Target, "Mina/Trains/01 Lossy.mp3")));
        Assert.False(Directory.Exists(Path.Combine(Target, "Mina", "Trains (2020)")));
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Cancel_stops_cleanly_and_the_next_sync_resumes()
    {
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgressCanceller(cts, afterFiles: 1);
        var r = await Engine().RunAsync(Plan(), progress, cts.Token);
        Assert.True(r.Cancelled);
        Assert.InRange(r.Added, 1, 3);
        Assert.Empty(Directory.GetFiles(Target, SyncEngine.TempPrefix + "*", SearchOption.AllDirectories));

        var plan = Plan();
        Assert.Equal(4 - r.Added, plan.Count(PlanAction.Add));
        await Engine().RunAsync(plan);
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Tag_edits_happen_before_any_converting_or_copying()
    {
        await Sync();
        // Two tag-only changes, plus a new song (copied) and a replaced one (new audio, converted again).
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Cd)!, _tracks.GetByPath(Mp3)!], new TagChanges { Comment = "retagged" });
        var added = Path.Combine(_lib, "Mina", "Trains", "03 new.flac");
        TestAudio.Make(added, "flac", 44100, 16, 880, 1.0);
        Tag(added, "New", "Mina", "Trains", 3, null);
        TestAudio.Make(HiRes, "flac", 96000, 24, 330, 1.5);
        Tag(HiRes, "Hi Res", "Aurora", "Snow", 1, null);
        await _scanner.ScanAllAsync();

        var plan = Plan();
        Assert.Equal(2, plan.Count(PlanAction.UpdateTags));
        Assert.True(plan.Count(PlanAction.Add) + plan.Count(PlanAction.Replace) >= 2);

        var started = new OrderRecorder();
        // One at a time, in plan order: the replaced "01 hires" comes before the retagged "02 cd", so only a
        // separate tag step puts the tag edits first.
        var engine = Engine();
        engine.MaxParallelConversions = 1;
        var r = await engine.RunAsync(plan, started);
        Assert.Equal(0, r.Failed);
        var order = started.Actions;
        var lastTag = order.FindLastIndex(a => a == PlanAction.UpdateTags);
        var firstWrite = order.FindIndex(a => a is PlanAction.Add or PlanAction.Replace or PlanAction.Repair);
        Assert.True(lastTag >= 0 && firstWrite > lastTag, string.Join(", ", order));
    }

    /// <summary>The order files start in (called directly by the engine, no thread hop).</summary>
    private sealed class OrderRecorder : IProgress<SyncProgress>
    {
        public List<PlanAction> Actions { get; } = [];
        public void Report(SyncProgress value)
        {
            if (value.Event is { Status: FileStatus.Started } e) lock (Actions) Actions.Add(e.Item.Action);
        }
    }

    private sealed class SyncProgressCanceller(CancellationTokenSource cts, int afterFiles) : IProgress<SyncProgress>
    {
        private int _done;
        public void Report(SyncProgress value)
        {
            if (value.Event?.Status == FileStatus.Done && Interlocked.Increment(ref _done) >= afterFiles) cts.Cancel();
        }
    }

    [Fact]
    public async Task Leftover_temp_files_from_a_crash_are_cleaned_up()
    {
        Directory.CreateDirectory(Path.Combine(Target, "Aurora"));
        var leftover = Path.Combine(Target, "Aurora", SyncEngine.TempPrefix + "deadbeef.flac");
        File.WriteAllText(leftover, "half written");
        await Sync();
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task Manifest_on_the_card_survives_a_reinstall()
    {
        await Sync();
        // Fresh DB, as after reinstalling the app or on another PC: links are re-made from the card's manifest.
        var (db2, _, tracks2, store2) = OpenDb("db2");
        store2.SavePreset(_preset);
        var lib = tracks2.GetAll();
        Assert.Empty(store2.GetManifest(_preset.Id));
        var manifest = ManifestFile.LoadForSync(store2, _preset, Target, lib);
        Assert.Equal(4, manifest.Count(e => e.Kind == EntryKind.Track));
        var plan = SyncPlanner.Plan(_preset, _dest, lib, _ => [], manifest, new BigDisk());
        Assert.All(plan.Items, i => Assert.Equal(PlanAction.Unchanged, i.Action)); // songs are recognised, nothing re-copied
        // Ids live in the database, so a fresh one gives albums new ids: the player covers are re-made under them.
        Assert.Equal(2, plan.Covers.Count(c => c.Action == PlanAction.Add));
        Assert.Equal(2, plan.Covers.Count(c => c.Action == PlanAction.Delete));
        Assert.Equal(4, store2.GetManifest(_preset.Id).Count(e => e.Kind == EntryKind.Track));
    }

    [Fact]
    public async Task Journal_keeps_the_card_manifest_current_after_every_file()
    {
        // With a long flush interval the full manifest is only written at the end; the journal covers the gap.
        var engine = new SyncEngine(_store, new Converter(FfmpegLocator.Require()), _dir.Sub("work"), _dir.Sub("logs")) { ManifestFlushInterval = TimeSpan.FromHours(1) };
        using var cts = new CancellationTokenSource();
        await engine.RunAsync(Plan(), new SyncProgressCanceller(cts, 2), cts.Token);
        var doc = ManifestFile.Read(Target)!;
        Assert.Equal(_store.GetManifest(_preset.Id).Count, doc.Entries.Count);
    }

    [Fact]
    public void Storage_shortfall_blocks_the_sync()
    {
        var plan = Plan(new TinyDisk());
        Assert.False(plan.Fits);
        Assert.True(plan.ToAddBytes > 0);
        Assert.True(Plan().Fits);
    }

    [Fact]
    public void Storage_numbers_add_up()
    {
        var plan = Plan();
        Assert.Equal(0, plan.SyncedBytes);
        Assert.Equal(plan.FreeBytes - plan.ToAddBytes, plan.ProjectedFree);
        Assert.Equal(plan.Items.Sum(i => i.EstimatedSize), plan.ToAddBytes);
    }

    [Fact]
    public void Conversion_size_is_estimated_from_duration_and_target_format()
    {
        // A 5-minute 24/96 master (~100 MB) going to 16/48: duration × 16/48 stereo × typical FLAC ratio ≈ 36 MB.
        var t = new Track { DurationMs = 300_000, Size = 100_000_000, Codec = AudioCodec.Flac, BitDepth = 24, SampleRate = 96000 };
        var est = SyncPlanner.Estimate(t, new FileDecision(FileAction.Convert, AudioCodec.Flac, 16, 48000, ".flac", ""));
        Assert.InRange(est, 30_000_000, 40_000_000);
        // Copies are their master's size.
        Assert.Equal(t.Size, SyncPlanner.Estimate(t, new FileDecision(FileAction.Copy, AudioCodec.Flac, 24, 96000, ".flac", "")));
    }

    [Theory]
    [InlineData("../outside.flac")]
    [InlineData("a/../../outside.flac")]
    [InlineData("")]
    public void Paths_outside_the_target_are_refused(string rel) =>
        Assert.Throws<InvalidOperationException>(() => SyncEngine.SafeFull(Target, rel));

    [Fact]
    public async Task Selected_playlists_are_exported_as_m3u8_and_kept_current()
    {
        var repo = new PlaylistRepository(_db);
        var mp3 = _tracks.GetByPath(Mp3)!;
        var hires = _tracks.GetByPath(HiRes)!;
        var cd = _tracks.GetByPath(Cd)!;
        var list = repo.Create("Road: Trip?", [mp3.Id, hires.Id]);
        _preset.Selection = new Selection { Playlists = [list.Id] };

        var r = await Sync();
        Assert.Equal(2, r.Added);
        Assert.Equal(1, r.Playlists);
        var file = Path.Combine(Target, "Playlists", "Road_ Trip_.m3u8");
        Assert.Equal("#EXTM3U\n#EXTINF:1,Mina - Lossy\n../Mina/Trains (2020)/01 - Lossy.mp3\n#EXTINF:2,Aurora - Hi Res\n../Aurora/Snow (2020)/01 - Hi Res.flac\n",
            File.ReadAllText(file));
        foreach (var e in M3u8.Load(file)) Assert.True(File.Exists(e.Path), e.Path);
        Assert.False(Plan().HasChanges);

        // Reorder and add: the playlist file follows, the new song is copied.
        repo.SetItems(list.Id, [hires.Id, cd.Id, mp3.Id]);
        var plan = Plan();
        Assert.Equal(PlanAction.Replace, plan.Playlists.Single().Action);
        r = await Engine().RunAsync(plan);
        Assert.Equal(1, r.Added);
        Assert.StartsWith("#EXTM3U\n#EXTINF:2,Aurora - Hi Res\n", File.ReadAllText(file));

        // Rename: new file, old one removed.
        repo.Rename(list.Id, "Commute");
        await Sync();
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(Target, "Playlists", "Commute.m3u8")));

        // Deselect: playlist file and its songs removed, folder cleaned up.
        _preset.Selection = new Selection();
        await Sync();
        Assert.False(Directory.Exists(Path.Combine(Target, "Playlists")));
        Assert.Empty(_store.GetManifest(_preset.Id));
    }

    [Fact]
    public async Task Playlist_export_never_overwrites_a_foreign_file_and_can_be_turned_off()
    {
        var repo = new PlaylistRepository(_db);
        var list = repo.Create("Mine", [_tracks.GetByPath(Mp3)!.Id]);
        var foreign = Path.Combine(Target, "Playlists", "Mine.m3u8");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign)!);
        File.WriteAllText(foreign, "my own playlist");
        _preset.Selection = new Selection { Playlists = [list.Id] };

        await Sync();
        Assert.Equal("my own playlist", File.ReadAllText(foreign));
        Assert.True(File.Exists(Path.Combine(Target, "Playlists", "Mine (2).m3u8")));

        _preset.ExportPlaylists = false;
        await Sync();
        Assert.False(File.Exists(Path.Combine(Target, "Playlists", "Mine (2).m3u8")));
        Assert.Equal("my own playlist", File.ReadAllText(foreign));
        Assert.True(File.Exists(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3"))); // songs still synced
    }

    [Fact]
    public async Task Cover_resize_option_shrinks_art_on_copies_only()
    {
        _preset.CoverMode = CoverMode.Resize;
        _preset.CoverMaxPx = 300;
        await Sync();
        var copy = DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac");
        var art = TagReader.ReadCover(copy)!;
        Assert.Equal((300, 300), ImageTools.Size(art));
        Assert.Equal((800, 800), ImageTools.Size(TagReader.ReadCover(Cd)!)); // master untouched
    }

    // ---------- first-synced time (JM21 step 3) ----------

    private ManifestEntry Entry(string rel) => _store.GetManifest(_preset.Id).Single(e => e.DestPath == rel);

    private const string LossyRel = "Mina/Trains (2020)/01 - Lossy.mp3";
    private const string HiResRel = "Aurora/Snow (2020)/01 - Hi Res.flac";

    [Fact]
    public async Task A_new_copy_records_when_it_was_first_synced()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        await Sync();
        var e = Entry(LossyRel);
        Assert.InRange(e.FirstSyncedAt, before, DateTime.UtcNow);
        Assert.Equal(e.SyncedAt, e.FirstSyncedAt);
        // The card's manifest has it too.
        var card = ManifestFile.Read(Target)!.Entries.Single(x => x.DestPath == LossyRel);
        Assert.Equal(e.FirstSyncedAt, card.FirstSyncedAt);
    }

    [Fact]
    public async Task Tag_only_update_keeps_first_synced()
    {
        await Sync();
        var first = Entry(HiResRel).FirstSyncedAt;
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(HiRes)!], new TagChanges { Comment = "changed" });
        Assert.Equal(1, (await Sync()).TagUpdates);
        var e = Entry(HiResRel);
        Assert.Equal(first, e.FirstSyncedAt);
        Assert.True(e.SyncedAt > first);
    }

    [Fact]
    public async Task Tag_only_rename_keeps_first_synced()
    {
        await Sync();
        var first = Entry(HiResRel).FirstSyncedAt;
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(HiRes)!], new TagChanges { Title = "Renamed" });
        await Sync();
        Assert.Equal(first, Entry("Aurora/Snow (2020)/01 - Renamed.flac").FirstSyncedAt);
    }

    [Fact]
    public async Task Re_encode_keeps_first_synced()
    {
        await Sync();
        var first = Entry(HiResRel).FirstSyncedAt;
        TestAudio.Make(HiRes, "flac", 96000, 24, 880, 1.5);
        Tag(HiRes, "Hi Res", "Aurora", "Snow", 1, null);
        await _scanner.ScanAllAsync();
        Assert.Equal(1, (await Sync()).Replaced);
        var e = Entry(HiResRel);
        Assert.Equal(first, e.FirstSyncedAt);
        Assert.True(e.SyncedAt > first);
    }

    [Fact]
    public async Task Repair_keeps_first_synced()
    {
        await Sync();
        var first = Entry(LossyRel).FirstSyncedAt;
        File.Delete(DestFile(Target, LossyRel));
        Assert.Equal(1, (await Sync()).Repaired);
        Assert.Equal(first, Entry(LossyRel).FirstSyncedAt);
    }

    [Fact]
    public async Task Move_keeps_first_synced()
    {
        await Sync();
        var first = Entry(LossyRel).FirstSyncedAt;
        _preset.NamingPattern = "{AlbumArtist}/{Album}/{Track:00} {Title}.{ext}";
        Assert.Equal(4, (await Sync()).Moved);
        Assert.Equal(first, Entry("Mina/Trains/01 Lossy.mp3").FirstSyncedAt);
    }

    [Fact]
    public async Task A_song_removed_from_the_card_and_added_again_counts_as_new()
    {
        await Sync();
        var first = Entry(LossyRel).FirstSyncedAt;
        var aside = _dir.Sub("aside.mp3");
        File.Move(Mp3, aside);
        await _scanner.ScanAllAsync();
        Assert.Equal(1, (await Sync()).Deleted);
        File.Move(aside, Mp3);
        await _scanner.ScanAllAsync();
        Assert.Equal(1, (await Sync()).Added);
        Assert.True(Entry(LossyRel).FirstSyncedAt > first);
    }

    [Fact]
    public async Task Entries_from_before_first_synced_existed_take_their_synced_time()
    {
        await Sync();
        var synced = Entry(LossyRel).SyncedAt;
        // Database rows from an older version: no first-synced time yet.
        using (var c = _db.Open())
            Dapper.SqlMapper.Execute(c, "UPDATE sync_manifest SET first_synced_at = ''; DELETE FROM settings WHERE key = 'sync_first_synced_filled';");
        var store = new SyncStore(_db);
        Assert.Equal(synced, store.GetManifest(_preset.Id).Single(e => e.DestPath == LossyRel).FirstSyncedAt);

        // A card manifest from an older version: no firstSyncedAt field.
        var file = Path.Combine(Target, ".tortunes", "manifest.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var e in json["Entries"]!.AsArray()) e!.AsObject().Remove("FirstSyncedAt");
        File.WriteAllText(file, json.ToJsonString());
        var card = ManifestFile.Read(Target)!.Entries.Single(x => x.DestPath == LossyRel);
        Assert.Equal(card.SyncedAt, card.FirstSyncedAt);
    }

    // ---------- waveforms (JM21 step 4) ----------

    [Fact]
    public async Task Sync_caches_a_waveform_for_every_song_on_the_card()
    {
        await Sync();
        var repo = new WaveformRepository(_db);
        foreach (var t in _tracks.GetAll())
        {
            var w = repo.Get(t.AudioHash);
            Assert.NotNull(w);
            Assert.Equal(120, w!.Length);
        }
    }

    [Fact]
    public async Task Tag_edits_never_recalculate_a_waveform()
    {
        await Sync();
        var repo = new WaveformRepository(_db);
        var hash = _tracks.GetByPath(Cd)!.AudioHash;
        repo.Set(hash, [7]); // marker: recalculating would overwrite it
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Cd)!], new TagChanges { Comment = "x" });
        Assert.Equal(hash, _tracks.GetByPath(Cd)!.AudioHash);
        await Sync();
        Assert.Equal([7], repo.Get(hash));
    }

    [Fact]
    public async Task A_waveform_that_fails_is_stored_empty_and_never_fails_the_sync()
    {
        var mp3 = _tracks.GetByPath(Mp3)!;
        File.WriteAllBytes(Mp3, new byte[mp3.Size]); // unreadable audio, same size and time: the scan keeps the old row
        File.SetLastWriteTimeUtc(Mp3, new DateTime(mp3.MtimeTicks, DateTimeKind.Utc));
        var r = await Sync(); // asserts Failed == 0
        Assert.Equal(4, r.Added);
        Assert.Empty(new WaveformRepository(_db).Get(mp3.AudioHash)!);
        Assert.Contains("waveform", File.ReadAllText(r.LogPath), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- player covers (JM21 step 5) ----------

    private string CoverFile(string albumUid) => Path.Combine(Target, ".tortunes", "covers", albumUid + ".jpg");

    [Fact]
    public async Task Every_album_on_the_card_gets_a_600px_cover_owned_by_the_manifest()
    {
        await Sync();
        var snow = _tracks.GetByPath(Cd)!.AlbumUid;
        var trains = _tracks.GetByPath(Mp3)!.AlbumUid; // art from the MP3; the WAV on the same album has none
        foreach (var uid in new[] { snow, trains })
        {
            var data = File.ReadAllBytes(CoverFile(uid));
            Assert.Equal("image/jpeg", ImageTools.MimeType(data));
            Assert.Equal((600, 600), ImageTools.Size(data));
        }
        var covers = _store.GetManifest(_preset.Id).Where(e => e.Kind == EntryKind.Cover).ToList();
        Assert.Equal(2, covers.Count);
        Assert.Contains(covers, e => e.DestPath == $".tortunes/covers/{snow}.jpg");
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task A_cover_is_rewritten_only_when_the_art_changes()
    {
        await Sync();
        var snow = _tracks.GetByPath(Cd)!.AlbumUid;
        var before = File.ReadAllBytes(CoverFile(snow));
        var written = File.GetLastWriteTimeUtc(CoverFile(snow));

        // A tag edit that doesn't touch the art leaves the cover alone.
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Cd)!], new TagChanges { Comment = "x" });
        var plan = Plan();
        Assert.All(plan.Covers, c => Assert.Equal(PlanAction.Unchanged, c.Action));
        await Engine().RunAsync(plan);
        Assert.Equal(written, File.GetLastWriteTimeUtc(CoverFile(snow)));

        // New art on the album: the cover is replaced.
        var red = TestAudio.MakePng(_dir.Path, 700, "red");
        await new TagEditService(_scanner).ApplyAsync([_tracks.GetByPath(Cd)!, _tracks.GetByPath(HiRes)!], new TagChanges { Cover = red });
        Assert.Equal(PlanAction.Replace, Plan().Covers.Single(c => c.AlbumUid == snow).Action);
        await Sync();
        Assert.NotEqual(before, File.ReadAllBytes(CoverFile(snow)));
    }

    [Fact]
    public async Task Covers_of_albums_no_longer_on_the_card_are_removed()
    {
        await Sync();
        var trains = _tracks.GetByPath(Mp3)!.AlbumUid;
        var foreign = Path.Combine(Target, ".tortunes", "covers", "mine.jpg");
        File.WriteAllText(foreign, "not ours");
        _preset.Selection = new Selection { Albums = [Grouping.AlbumKey(_tracks.GetByPath(Cd)!)] };
        await Sync();
        Assert.False(File.Exists(CoverFile(trains)));
        Assert.Single(_store.GetManifest(_preset.Id), e => e.Kind == EntryKind.Cover);
        Assert.True(File.Exists(foreign)); // never touch what we didn't create
    }

    [Fact]
    public async Task An_album_without_embedded_art_uses_cover_jpg_from_its_folder()
    {
        TestAudio.SetTags(Mp3, t => t.Pictures = []);
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Mp3)!, "cover.jpg"), ImageTools.FitJpeg(TestAudio.MakePng(_dir.Path, 500, "blue"), 500));
        await _scanner.ScanAllAsync();
        await Sync();
        Assert.Equal((600, 600), ImageTools.Size(File.ReadAllBytes(CoverFile(_tracks.GetByPath(Mp3)!.AlbumUid))));
    }

    // ---------- favorites sync (JM21 step 6) ----------

    private string FavoritesFile => Path.Combine(Target, ".tortunes", "favorites.json");

    private void WriteCardFavorites(params (string Type, string Id, bool Fav, DateTime At)[] items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FavoritesFile)!);
        var list = string.Join(",\n", items.Select(i =>
            $$"""    { "type": "{{i.Type}}", "id": "{{i.Id}}", "favorite": {{(i.Fav ? "true" : "false")}}, "changedAt": "{{i.At:yyyy-MM-ddTHH:mm:ssZ}}" }"""));
        File.WriteAllText(FavoritesFile, $$"""{ "formatVersion": 1, "items": [{{"\n"}}{{list}}{{"\n"}}] }""");
    }

    private static System.Text.Json.JsonElement ReadJson(string path) => System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement;

    [Fact]
    public async Task Favorites_from_the_card_are_merged_and_all_favorites_written_back()
    {
        await Sync();
        var favs = new FavoritesRepository(_db);
        var lossy = _tracks.GetByPath(Mp3)!;
        var cd = _tracks.GetByPath(Cd)!;
        var t0 = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
        favs.Set(FavoriteType.Track, cd.Uid, true, t0);                    // desktop only
        favs.Set(FavoriteType.Album, lossy.AlbumUid, true, t0.AddHours(1)); // desktop newer than the card
        WriteCardFavorites(
            ("track", lossy.Uid, true, t0),                  // hearted on the JM21
            ("album", lossy.AlbumUid, false, t0),             // older than the desktop: ignored
            ("artist", lossy.ArtistUid, true, t0.AddDays(1)));

        var plan = Plan();
        Assert.True(plan.HasChanges); // only favorites changed, and that's enough to sync
        var r = await Engine().RunAsync(plan);
        Assert.Equal(0, r.Failed);
        Assert.Equal(2, r.FavoritesFromCard);
        Assert.Contains("2 favorites from TorTunes on your device", r.Summary);
        Assert.Contains("2 favorites from TorTunes on your device", File.ReadAllText(r.LogPath));

        Assert.True(favs.IsFavorite(FavoriteType.Track, lossy.Uid));
        Assert.True(favs.IsFavorite(FavoriteType.Album, lossy.AlbumUid));
        Assert.True(favs.IsFavorite(FavoriteType.Artist, lossy.ArtistUid));

        var json = ReadJson(FavoritesFile);
        Assert.Equal(1, json.GetProperty("formatVersion").GetInt32());
        var items = json.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(4, items.Count); // all of them, including the desktop-only one
        var album = items.Single(i => i.GetProperty("id").GetString() == lossy.AlbumUid);
        Assert.Equal("album", album.GetProperty("type").GetString());
        Assert.True(album.GetProperty("favorite").GetBoolean());
        Assert.Equal("2026-12-01T21:00:00Z", album.GetProperty("changedAt").GetString());
        Assert.False(Directory.EnumerateFiles(Path.GetDirectoryName(FavoritesFile)!, "*.tmp").Any());

        Assert.False(Plan().HasChanges); // card and desktop agree now
    }

    [Fact]
    public async Task A_missing_favorites_file_is_created_with_the_desktop_favorites()
    {
        new FavoritesRepository(_db).Set(FavoriteType.Track, _tracks.GetByPath(Cd)!.Uid, true);
        var r = await Sync();
        Assert.Equal(0, r.FavoritesFromCard);
        Assert.Single(ReadJson(FavoritesFile).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_broken_favorites_file_is_logged_and_left_alone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FavoritesFile)!);
        File.WriteAllText(FavoritesFile, "{ not json");
        var r = await Sync(); // asserts Failed == 0
        Assert.Equal("{ not json", File.ReadAllText(FavoritesFile));
        Assert.Contains("favorites.json", File.ReadAllText(r.LogPath));
    }

    [Fact]
    public async Task Sync_never_deletes_the_favorites_file()
    {
        await Sync();
        WriteCardFavorites(("track", "t_unknown", true, DateTime.UtcNow));
        _preset.Selection = new Selection(); // nothing selected: everything we created goes
        await Sync();
        Assert.True(File.Exists(FavoritesFile));
        Assert.Contains("t_unknown", File.ReadAllText(FavoritesFile)); // ids not in the library are kept too
    }

    // ---------- library.json (JM21 step 7) ----------

    private string LibraryFile => Path.Combine(Target, ".tortunes", "library.json");

    private static List<System.Text.Json.JsonElement> Arr(System.Text.Json.JsonElement e, string name) => e.GetProperty(name).EnumerateArray().ToList();
    private static string Str(System.Text.Json.JsonElement e, string name) => e.GetProperty(name).GetString()!;

    [Fact]
    public async Task Library_json_describes_exactly_what_is_on_the_card()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        await Sync();
        var lib = ReadJson(LibraryFile);
        Assert.Equal(1, lib.GetProperty("formatVersion").GetInt32());
        Assert.Equal("Test card", Str(lib, "presetName"));
        Assert.StartsWith("TorTunes Desktop", Str(lib, "generator"));
        Assert.InRange(DateTime.Parse(Str(lib, "generatedAt"), null, System.Globalization.DateTimeStyles.AdjustToUniversal), before, DateTime.UtcNow.AddSeconds(1));
        Assert.EndsWith("Z", Str(lib, "generatedAt"));

        var tracks = Arr(lib, "tracks");
        Assert.Equal(4, tracks.Count);
        foreach (var t in tracks)
        {
            var path = Str(t, "path");
            Assert.DoesNotContain("\\", path);
            Assert.False(Path.IsPathRooted(path));
            Assert.True(File.Exists(Path.Combine(Target, path)), path);
            Assert.Equal(120, Convert.FromBase64String(Str(t, "waveform")).Length);
            Assert.Matches("^t_[0-9a-f]{32}$", Str(t, "id"));
        }
        var hires = tracks.Single(t => Str(t, "title") == "Hi Res");
        var mine = _tracks.GetByPath(HiRes)!;
        Assert.Equal(mine.Uid, Str(hires, "id"));
        Assert.Equal(HiResRel, Str(hires, "path"));
        Assert.Equal("Aurora", Str(hires, "artist"));
        Assert.Equal(mine.ArtistUid, Str(hires, "artistId"));
        Assert.Equal(mine.AlbumUid, Str(hires, "albumId"));
        Assert.Equal(1, hires.GetProperty("discNo").GetInt32());
        Assert.Equal(1, hires.GetProperty("trackNo").GetInt32());
        Assert.InRange(hires.GetProperty("durationMs").GetInt64(), 1400, 1600);
        Assert.Equal("FLAC 16/48", Str(hires, "format")); // the converted copy, not the 24/96 master
        Assert.Equal("MP3 128 kbps", Str(tracks.Single(t => Str(t, "title") == "Lossy"), "format"));

        var albums = Arr(lib, "albums");
        Assert.Equal(2, albums.Count);
        var snow = albums.Single(a => Str(a, "id") == mine.AlbumUid);
        Assert.Equal("Snow", Str(snow, "title"));
        Assert.Equal(mine.ArtistUid, Str(snow, "artistId"));
        Assert.Equal(2020, snow.GetProperty("year").GetInt32());
        Assert.Equal($".tortunes/covers/{mine.AlbumUid}.jpg", Str(snow, "cover"));
        Assert.True(File.Exists(Path.Combine(Target, Str(snow, "cover"))));
        Assert.Equal([mine.Uid, _tracks.GetByPath(Cd)!.Uid], Arr(snow, "trackIds").Select(x => x.GetString()));

        var artists = Arr(lib, "artists");
        Assert.Equal(["Aurora", "Mina"], artists.Select(a => Str(a, "name")).Order());
        Assert.All(artists, a => Assert.Matches("^ar_[0-9a-f]{32}$", Str(a, "id")));

        var recent = Arr(lib, "recentlyAdded");
        Assert.Equal(2, recent.Count);
        var addedAt = recent.Select(r => DateTime.Parse(Str(r, "addedAt"), null, System.Globalization.DateTimeStyles.AdjustToUniversal)).ToList();
        Assert.True(addedAt[0] >= addedAt[1], "newest first");
        Assert.Empty(Arr(lib, "playlists"));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(Target, ".tortunes")), f => Path.GetFileName(f).StartsWith(SyncEngine.TempPrefix));
    }

    [Fact]
    public async Task Library_json_ids_stay_the_same_across_syncs_and_tag_edits()
    {
        await Sync();
        string Ids() => string.Join(",", Arr(ReadJson(LibraryFile), "tracks").Select(t => Str(t, "id") + Str(t, "albumId") + Str(t, "artistId")).Order());
        var first = Ids();
        await new TagEditService(_scanner).ApplyAsync(_tracks.GetAll().Where(t => t.Album == "Snow").ToList(), new TagChanges { Album = "Snow (Deluxe)" });
        await Sync();
        Assert.Equal(first, Ids());
        Assert.Contains(Arr(ReadJson(LibraryFile), "albums"), a => Str(a, "title") == "Snow (Deluxe)");
    }

    [Fact]
    public async Task Library_json_lists_only_songs_on_the_card()
    {
        _preset.Selection = new Selection { Albums = [Grouping.AlbumKey(_tracks.GetByPath(Cd)!)] };
        await Sync();
        var lib = ReadJson(LibraryFile);
        Assert.Equal(2, Arr(lib, "tracks").Count);
        Assert.Single(Arr(lib, "albums"));
        Assert.Equal("Aurora", Str(Arr(lib, "artists").Single(), "name"));
    }

    [Fact]
    public async Task Library_json_has_the_presets_playlists_with_songs_on_the_card()
    {
        var repo = new PlaylistRepository(_db);
        var list = repo.Create("Late night", [_tracks.GetByPath(Mp3)!.Id, _tracks.GetByPath(Cd)!.Id]);
        repo.Create("Not on this card", [_tracks.GetByPath(Wav)!.Id]);
        _preset.Selection = new Selection { Playlists = [list.Id] };
        _preset.ExportPlaylists = false; // the player gets them whether or not .m3u8 files are written
        await Sync();
        var p = Arr(ReadJson(LibraryFile), "playlists").Single();
        Assert.Equal(list.Uid, Str(p, "id"));
        Assert.Equal("Late night", Str(p, "name"));
        Assert.Equal([_tracks.GetByPath(Mp3)!.Uid, _tracks.GetByPath(Cd)!.Uid], Arr(p, "trackIds").Select(x => x.GetString()));
    }

    [Fact]
    public async Task Recently_added_uses_when_albums_first_came_onto_the_card()
    {
        _preset.Selection = new Selection { Albums = [Grouping.AlbumKey(_tracks.GetByPath(Mp3)!)] };
        await Sync();
        await Task.Delay(1100); // a later second
        _preset.Selection = new Selection { All = true };
        await Sync();
        var recent = Arr(ReadJson(LibraryFile), "recentlyAdded");
        Assert.Equal(_tracks.GetByPath(Cd)!.AlbumUid, Str(recent[0], "albumId")); // added second, so newest
        Assert.Equal(_tracks.GetByPath(Mp3)!.AlbumUid, Str(recent[1], "albumId"));
        var trainsFirst = _store.GetManifest(_preset.Id).Where(e => e.DestPath.StartsWith("Mina/")).Max(e => e.FirstSyncedAt);
        Assert.Equal(PlayerFiles.Time(trainsFirst), Str(recent[1], "addedAt"));
    }

    [Fact]
    public async Task Preview_counts_what_library_json_and_favorites_json_would_hold_without_writing()
    {
        new FavoritesRepository(_db).Set(FavoriteType.Track, _tracks.GetByPath(Cd)!.Uid, true);
        var plan = Plan();
        var p = PlayerFiles.Preview(plan, new FavoritesRepository(_db).GetAll());
        Assert.Equal((4, 2, 2, 2, 1), (p.Tracks, p.Albums, p.Artists, p.Covers, p.Favorites));
        Assert.False(Directory.Exists(Path.Combine(Target, ".tortunes")));
    }

    [Fact]
    public async Task A_card_without_library_json_or_with_an_outdated_one_needs_a_sync()
    {
        await Sync();
        Assert.False(Plan().HasChanges);
        File.Delete(LibraryFile);
        var plan = Plan();
        Assert.True(plan.LibraryNeedsWrite);
        Assert.True(plan.HasChanges);
        await Engine().RunAsync(plan);
        Assert.True(File.Exists(LibraryFile));
        Assert.False(Plan().HasChanges);

        // A sync that stopped after copying songs but before library.json leaves it older than the manifest.
        File.SetLastWriteTimeUtc(LibraryFile, DateTime.UtcNow.AddMinutes(-10));
        Assert.True(Plan().LibraryNeedsWrite);
    }

    [Fact]
    public async Task A_cancelled_sync_does_not_write_library_json()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = await Engine().RunAsync(Plan(), null, cts.Token);
        Assert.True(r.Cancelled);
        Assert.False(File.Exists(LibraryFile));
    }

    // ---------- preset option (JM21 step 8) ----------

    [Fact]
    public void Player_files_are_on_by_default_including_for_presets_saved_before_the_option()
    {
        Assert.True(new Preset().WritePlayerFiles);
        var old = System.Text.Json.JsonSerializer.Deserialize<Preset>("""{ "Name": "Old" }""", SyncStore.Json)!;
        Assert.True(old.WritePlayerFiles);
    }

    [Fact]
    public async Task With_player_files_off_only_the_songs_are_synced()
    {
        _preset.WritePlayerFiles = false;
        new FavoritesRepository(_db).Set(FavoriteType.Track, _tracks.GetByPath(Cd)!.Uid, true);
        WriteCardFavorites(("track", _tracks.GetByPath(Mp3)!.Uid, true, DateTime.UtcNow));
        var cardFavorites = File.ReadAllText(FavoritesFile);

        var plan = Plan();
        Assert.Empty(plan.Covers);
        Assert.False(plan.FavoritesNeedSync);
        Assert.False(plan.LibraryNeedsWrite);
        var r = await Sync();
        Assert.Equal(4, r.Added);
        Assert.False(File.Exists(LibraryFile));
        Assert.False(Directory.Exists(Path.Combine(Target, ".tortunes", "covers")));
        Assert.Equal(cardFavorites, File.ReadAllText(FavoritesFile)); // neither read nor written
        Assert.False(new FavoritesRepository(_db).IsFavorite(FavoriteType.Track, _tracks.GetByPath(Mp3)!.Uid));
        Assert.Null(new WaveformRepository(_db).Get(_tracks.GetByPath(Cd)!.AudioHash));
        Assert.False(Plan().HasChanges);
    }

    [Fact]
    public async Task Turning_player_files_off_leaves_existing_covers_alone()
    {
        await Sync();
        _preset.WritePlayerFiles = false;
        Assert.False(Plan().HasChanges);
        await Engine().RunAsync(Plan());
        Assert.True(File.Exists(CoverFile(_tracks.GetByPath(Cd)!.AlbumUid)));
    }

    // ---------------------------------------------------------------
    // Conversion rules: other formats (AAC, MP3, ALAC)

    private static ConversionRule[] RulesToAac(int kbps = 192) =>
    [
        new() { Source = RuleSource.FlacOrAlac, When = RuleWhen.UpTo, MaxBitDepth = 16, MaxSampleRate = 48000, Action = RuleAction.Copy },
        new() { Source = RuleSource.AnyLossless, When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Aac, OutBitrate = kbps, CoverMaxPx = 300 },
        new() { Source = RuleSource.Lossy, When = RuleWhen.Any, Action = RuleAction.Copy },
    ];

    [Fact]
    public async Task Rules_can_convert_to_AAC_and_only_the_files_a_rule_changes_are_redone()
    {
        _preset.Profile.Rules = [.. RulesToAac()];
        var r = await Sync();
        Assert.Equal(4, r.Added);

        // Hi-res FLAC and the WAV became AAC in an .m4a with the tags and a small cover; the CD FLAC and MP3 were copied.
        var hires = DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.m4a");
        var aac = TagReader.Read(hires);
        Assert.Equal(AudioCodec.Aac, aac.Codec);
        Assert.Equal("Hi Res", aac.Title);
        Assert.Equal("Aurora", aac.Artist);
        Assert.True(aac.HasCover);
        Assert.True(File.Exists(DestFile(Target, "Mina/Trains (2020)/02 - PCM.m4a")));
        Assert.Equal(File.ReadAllBytes(Cd), File.ReadAllBytes(DestFile(Target, "Aurora/Snow (2020)/02 - CD.flac")));
        Assert.Equal(File.ReadAllBytes(Mp3), File.ReadAllBytes(DestFile(Target, "Mina/Trains (2020)/01 - Lossy.mp3")));
        using (var f = TagLib.File.Create(hires)) Assert.True(f.Tag.Pictures[0].Data.Count > 0);

        var manifest = _store.GetManifest(_preset.Id).Where(m => m.Kind == EntryKind.Track).ToList();
        Assert.Equal(2, manifest.Count(m => m.OutCodec == "AAC"));
        Assert.All(manifest.Where(m => m.OutCodec == "AAC"), m => Assert.Equal(0, m.OutBitDepth));

        Assert.False(Plan().HasChanges);

        // A different bit rate redoes the two converted songs and leaves the copies alone.
        _preset.Profile.Rules = [.. RulesToAac(128)];
        var plan = Plan();
        Assert.Equal(2, plan.Count(PlanAction.Replace));
        Assert.Equal(2, plan.Count(PlanAction.Unchanged));
    }

    [Fact]
    public async Task Rules_can_convert_to_MP3_with_ID3v2_3_tags()
    {
        _preset.Profile.Rules =
        [
            new() { Source = RuleSource.WavOrAiff, When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Mp3, OutBitrate = 192 },
        ];
        var r = await Sync();
        Assert.Equal(4, r.Added); // a song no rule fits is copied as it is

        var mp3 = DestFile(Target, "Mina/Trains (2020)/02 - PCM.mp3");
        Assert.Equal(AudioCodec.Mp3, TagReader.Read(mp3).Codec);
        Assert.Equal("PCM", TagReader.Read(mp3).Title);
        using var f = TagLib.File.Create(mp3);
        Assert.Equal(3, ((TagLib.Id3v2.Tag)f.GetTag(TagLib.TagTypes.Id3v2)).Version);
        Assert.True(File.Exists(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.flac"))); // untouched by any rule: copied
    }

    [Fact]
    public async Task Rules_can_convert_to_ALAC_without_going_above_the_song()
    {
        _preset.Profile.Rules =
        [
            new() { Source = RuleSource.AnyLossless, When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Alac, OutBitDepth = 24, OutSampleRate = 192000 },
        ];
        await Sync();
        var alac = TagReader.Read(DestFile(Target, "Aurora/Snow (2020)/02 - CD.m4a"));
        Assert.Equal(AudioCodec.Alac, alac.Codec);
        Assert.Equal(44100, alac.SampleRate); // a CD-quality song stays CD quality (TagLib does not report ALAC bit depth)
        var hi = TagReader.Read(DestFile(Target, "Aurora/Snow (2020)/01 - Hi Res.m4a"));
        Assert.Equal(AudioCodec.Alac, hi.Codec); // (TagLib misreads the rate of hi-res ALAC; ffmpeg writes 96 kHz / 24-bit correctly)
    }

    // ---------------------------------------------------------------
    // Planning without the card (the next-sync line while it's disconnected)

    private SyncPlan OfflinePlan() => SyncPlanner.Plan(_preset, Path.Combine(_dir.Path, "nowhere"), _tracks.GetAll(), _ => [], _store.GetManifest(_preset.Id),
        storage: new TinyDisk(), snapshot: DestinationSnapshot.FromManifest(_store.GetManifest(_preset.Id)), offline: true);

    [Fact]
    public async Task Planning_without_the_card_uses_what_the_last_sync_left_on_it()
    {
        await Sync();
        Directory.Delete(Target, recursive: true); // the card is "out": nothing to read
        var plan = OfflinePlan();
        Assert.False(plan.HasChanges);

        // The library changed since: one song is no longer selected, one new song arrives.
        _preset.Selection = new Selection { Tracks = [PathUtil.Key(HiRes), PathUtil.Key(Cd), PathUtil.Key(Mp3)] };
        var after = OfflinePlan();
        Assert.Equal(1, after.Count(PlanAction.Delete));

        // Rules changing is seen too: the hi-res song becomes an AAC.
        _preset.Selection = new Selection { All = true };
        _preset.Profile.Rules = [.. RulesToAac()];
        Assert.True(OfflinePlan().Count(PlanAction.Replace) >= 1);
    }
}
