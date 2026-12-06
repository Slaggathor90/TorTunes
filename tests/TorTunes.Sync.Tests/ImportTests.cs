using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Core.Tests;
using TorTunes.Sync.Import;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>Import to Library: naming, skip rules, copy/convert decisions, safe writes, renaming after cleanup.</summary>
public class ImportTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static Track T(string title = "Ghost", string artist = "Karnivool", string album = "In Verses", int year = 2026, int track = 1,
        int disc = 0, int discTotal = 0, AudioCodec codec = AudioCodec.Flac, int bits = 16, int rate = 44100, string? path = null, string hash = "") =>
        new()
        {
            Title = title, Artist = artist, Album = album, Year = year, TrackNo = track, DiscNo = disc, DiscTotal = discTotal,
            Codec = codec, BitDepth = bits, SampleRate = rate, Path = path ?? TestPaths.Win(@"C:\In\a.flac"), AudioHash = hash, Size = 1000, DurationMs = 1000,
        };

    private static ImportPlan Plan(IReadOnlyList<Track> sources, ImportMode mode = ImportMode.Copy, ImportQuality q = ImportQuality.Original,
        IReadOnlyList<Track>? library = null, Func<string, bool>? exists = null) =>
        ImportPlanner.Plan(sources, TestPaths.Win(@"C:\Music"), mode, q, library ?? [], [TestPaths.Win(@"C:\Music")], exists ?? (_ => false));

    // ---------- naming ----------

    [Fact]
    public void Names_are_artist_year_album_track_title() =>
        Assert.Equal("Karnivool/2026 In Verses/01 Ghost.flac", ImportPlanner.RelPathFor(T(), ".flac", false));

    [Fact]
    public void Missing_year_and_track_leave_no_stray_spaces() =>
        Assert.Equal("Karnivool/In Verses/Ghost.mp3", ImportPlanner.RelPathFor(T(year: 0, track: 0), ".mp3", false));

    [Fact]
    public void Multi_disc_albums_get_a_disc_prefix()
    {
        var plan = Plan([T(disc: 1, path: TestPaths.Win(@"C:\In\1.flac")), T(title: "Two", disc: 2, track: 3, path: TestPaths.Win(@"C:\In\2.flac"))]);
        Assert.Equal("Karnivool/2026 In Verses/1-01 Ghost.flac", plan.Items[0].DestRelPath);
        Assert.Equal("Karnivool/2026 In Verses/2-03 Two.flac", plan.Items[1].DestRelPath);
    }

    [Fact]
    public void Taken_names_get_a_number()
    {
        var plan = Plan([T(path: TestPaths.Win(@"C:\In\1.flac")), T(path: TestPaths.Win(@"C:\In\2.flac"))],
            exists: p => p.EndsWith(Path.Combine("Karnivool", "2026 In Verses", "01 Ghost.flac")));
        Assert.Equal("Karnivool/2026 In Verses/01 Ghost (2).flac", plan.Items[0].DestRelPath);
        Assert.Equal("Karnivool/2026 In Verses/01 Ghost (3).flac", plan.Items[1].DestRelPath);
    }

    // ---------- skip rules ----------

    [Fact]
    public void Files_already_in_a_library_folder_are_skipped()
    {
        var plan = Plan([T(path: TestPaths.Win(@"C:\Music\Karnivool\x.flac"))]);
        Assert.True(plan.Items[0].Skipped);
        Assert.Empty(plan.ToImport);
    }

    [Fact]
    public void Same_audio_as_a_library_song_is_skipped()
    {
        var lib = new Track { Path = TestPaths.Win(@"C:\Music\k.flac"), RelPath = "k.flac", AudioHash = "abc" };
        var plan = Plan([T(hash: "abc"), T(title: "Other", hash: "def", path: TestPaths.Win(@"C:\In\b.flac"))], library: [lib]);
        Assert.Contains("Already in your library", plan.Items[0].SkipReason);
        Assert.False(plan.Items[1].Skipped);
    }

    [Fact]
    public void The_same_song_twice_in_one_import_goes_in_once()
    {
        var plan = Plan([T(hash: "abc", path: TestPaths.Win(@"C:\In\a.flac")), T(hash: "abc", path: TestPaths.Win(@"C:\In\copy of a.flac"))]);
        Assert.Single(plan.ToImport);
        Assert.Contains("Same song", plan.Items[1].SkipReason);
    }

    // ---------- copy / convert ----------

    [Fact]
    public void Copy_mode_copies_everything_as_is()
    {
        var plan = Plan([T(codec: AudioCodec.Wav, path: TestPaths.Win(@"C:\In\a.WAV")), T(title: "B", codec: AudioCodec.Flac, bits: 24, rate: 192000, path: TestPaths.Win(@"C:\In\b.flac"))]);
        Assert.All(plan.ToImport, i => Assert.Equal(FileAction.Copy, i.Decision!.Action));
        Assert.EndsWith(".wav", plan.Items[0].DestRelPath);
        Assert.False(plan.NeedsFfmpeg);
    }

    [Fact]
    public void Convert_mode_turns_lossless_into_flac_and_never_touches_lossy()
    {
        var plan = Plan([
            T(title: "Wav", codec: AudioCodec.Wav, path: TestPaths.Win(@"C:\In\1.wav")),
            T(title: "Alac", codec: AudioCodec.Alac, bits: 24, rate: 48000, path: TestPaths.Win(@"C:\In\2.m4a")),
            T(title: "Flac", codec: AudioCodec.Flac, path: TestPaths.Win(@"C:\In\3.flac")),
            T(title: "Mp3", codec: AudioCodec.Mp3, bits: 0, path: TestPaths.Win(@"C:\In\4.mp3")),
        ], ImportMode.Convert);
        var d = plan.Items.Select(i => i.Decision!).ToList();
        Assert.Equal((FileAction.Convert, ".flac", 16, 44100), (d[0].Action, d[0].OutExtension, d[0].OutBitDepth, d[0].OutSampleRate));
        Assert.Equal((FileAction.Convert, 24, 48000), (d[1].Action, d[1].OutBitDepth, d[1].OutSampleRate));
        Assert.Equal(FileAction.Copy, d[2].Action);
        Assert.Equal(FileAction.Copy, d[3].Action);
        Assert.EndsWith(".mp3", plan.Items[3].DestRelPath);
        Assert.True(plan.NeedsFfmpeg);
    }

    [Fact]
    public void Convert_can_skip_quality_groups_which_are_then_copied_as_they_are()
    {
        var plan = ImportPlanner.Plan([
            T(title: "Hi", bits: 24, rate: 192000, path: TestPaths.Win(@"C:\In\1.flac")),
            T(title: "Mid", bits: 24, rate: 48000, path: TestPaths.Win(@"C:\In\2.flac")),
            T(title: "Wav", codec: AudioCodec.Wav, bits: 24, rate: 192000, path: TestPaths.Win(@"C:\In\3.wav")),
        ], TestPaths.Win(@"C:\Music"), ImportMode.Convert, ImportQuality.Max16x44, [], [TestPaths.Win(@"C:\Music")], _ => false,
            skipConvertGroups: new HashSet<string> { "FLAC 24/48", "WAV 24/192" });
        var d = plan.Items.Select(i => i.Decision!).ToList();
        Assert.Equal((FileAction.Convert, 16, 44100), (d[0].Action, d[0].OutBitDepth, d[0].OutSampleRate));
        Assert.Equal((FileAction.Copy, 24, 48000), (d[1].Action, d[1].OutBitDepth, d[1].OutSampleRate));
        Assert.Equal(FileAction.Copy, d[2].Action);
        Assert.EndsWith(".wav", plan.Items[2].DestRelPath);
    }

    [Fact]
    public void Album_quality_summarises_mixed_formats()
    => TestCulture.Invariant(() =>
    {
        Track L(AudioCodec c, int bits, int rate) => new() { Codec = c, BitDepth = bits, SampleRate = rate };
        Track Y(AudioCodec c, int kbps) => new() { Codec = c, Bitrate = kbps };
        Assert.Equal("FLAC 24/96", Track.QualitySummary([L(AudioCodec.Flac, 24, 96000), L(AudioCodec.Flac, 24, 96000)]));
        Assert.Equal("MP3 192–320 kbps", Track.QualitySummary([Y(AudioCodec.Mp3, 320), Y(AudioCodec.Mp3, 192), Y(AudioCodec.Mp3, 256)]));
        Assert.Equal("FLAC 16/44.1, FLAC 24/96", Track.QualitySummary([L(AudioCodec.Flac, 24, 96000), L(AudioCodec.Flac, 16, 44100), L(AudioCodec.Flac, 16, 44100)]));
        Assert.Equal("AAC, FLAC", Track.QualitySummary([Y(AudioCodec.Aac, 256), Y(AudioCodec.Aac, 128), L(AudioCodec.Flac, 16, 44100), L(AudioCodec.Flac, 24, 48000)]));
    });

    [Theory]
    [InlineData(ImportQuality.Original, 24, 192000, false, 24, 192000)]
    [InlineData(ImportQuality.Max24x96, 24, 192000, true, 24, 96000)]
    [InlineData(ImportQuality.Max24x96, 24, 176400, true, 24, 88200)]
    [InlineData(ImportQuality.Max16x44, 24, 96000, true, 16, 44100)]
    [InlineData(ImportQuality.Max16x44, 16, 44100, false, 16, 44100)]
    public void Quality_caps_only_ever_lower(ImportQuality q, int bits, int rate, bool converts, int outBits, int outRate)
    {
        var d = Plan([T(bits: bits, rate: rate)], ImportMode.Convert, q).Items[0].Decision!;
        Assert.Equal(converts, d.Action == FileAction.Convert);
        Assert.Equal((outBits, outRate), (d.OutBitDepth, d.OutSampleRate));
    }

    [Fact]
    public void A_cd_quality_wav_is_never_raised_by_a_higher_cap()
    {
        var d = Plan([T(codec: AudioCodec.Wav, bits: 16, rate: 44100, path: TestPaths.Win(@"C:\In\a.wav"))], ImportMode.Convert, ImportQuality.Max24x96).Items[0].Decision!;
        Assert.Equal((16, 44100), (d.OutBitDepth, d.OutSampleRate));
    }

    // ---------- running against throwaway folders ----------

    private (string Src, string Lib, Track Flac, Track Wav, Track Mp3) MakeSources()
    {
        var src = _dir.Sub("Downloads", "Rip");
        var lib = _dir.Sub("Music");
        Directory.CreateDirectory(lib);
        var cover = TestAudio.MakePng(_dir.Path, 300, "teal");
        var flac = TestAudio.Make(Path.Combine(src, "track1.flac"), "flac", 96000, 24, 440, 1.0);
        var wav = TestAudio.Make(Path.Combine(src, "track2.wav"), "wav", 44100, 16, 550, 1.0);
        var mp3 = TestAudio.Make(Path.Combine(src, "extra", "track3.mp3"), "mp3", 44100, 16, 660, 1.0);
        void Tag(string p, string title, uint n) => TestAudio.SetTags(p, t =>
        {
            t.Title = title; t.Performers = ["Karnivool"]; t.AlbumArtists = ["Karnivool"]; t.Album = "In Verses"; t.Year = 2026; t.Track = n;
        }, cover);
        Tag(flac, "Ghost", 1);
        Tag(wav, "Second", 2);
        Tag(mp3, "Third", 3);
        File.WriteAllText(Path.Combine(src, "notes.txt"), "not music");
        return (src, lib, TagReader.Read(flac), TagReader.Read(wav), TagReader.Read(mp3));
    }

    [Fact]
    public void Find_audio_searches_subfolders_and_ignores_other_files()
    {
        var (src, _, _, _, _) = MakeSources();
        var found = ImportPlanner.FindAudio([src]);
        Assert.Equal(3, found.Count);
        Assert.DoesNotContain(found, f => f.EndsWith(".txt"));
    }

    [Fact]
    public async Task Copy_import_writes_exact_copies_and_leaves_the_originals_alone()
    {
        var (src, lib, flac, wav, mp3) = MakeSources();
        var before = Directory.GetFiles(src, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
        var plan = ImportPlanner.Plan([flac, wav, mp3], lib, ImportMode.Copy, ImportQuality.Original, [], [lib]);

        var r = await new LibraryImporter(null).RunAsync(plan);

        Assert.Empty(r.Failed);
        Assert.Equal(3, r.Imported.Count);
        var ghost = Path.Combine(lib, "Karnivool", "2026 In Verses", "01 Ghost.flac");
        Assert.Equal(File.ReadAllBytes(flac.Path), File.ReadAllBytes(ghost));
        Assert.True(File.Exists(Path.Combine(lib, "Karnivool", "2026 In Verses", "02 Second.wav")));
        Assert.True(File.Exists(Path.Combine(lib, "Karnivool", "2026 In Verses", "03 Third.mp3")));
        foreach (var (f, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(f));
        Assert.Empty(Directory.GetFiles(lib, ".tortunes-*", SearchOption.AllDirectories));
        Assert.Contains(PathUtil.Normalize(Path.Combine(lib, "Karnivool")), r.CreatedFolders);
    }

    [Fact]
    public async Task Convert_import_makes_flac_with_tags_and_copies_mp3()
    {
        var (_, lib, flac, wav, mp3) = MakeSources();
        var plan = ImportPlanner.Plan([flac, wav, mp3], lib, ImportMode.Convert, ImportQuality.Max16x44, [], [lib]);
        var r = await new LibraryImporter(new Converter(TestAudio.Ffmpeg)).RunAsync(plan);

        Assert.Empty(r.Failed);
        var hi = TagReader.Read(Path.Combine(lib, "Karnivool", "2026 In Verses", "01 Ghost.flac"));
        Assert.Equal((16, 44100), (hi.BitDepth, hi.SampleRate)); // the CD cap: 16-bit/44.1
        Assert.Equal("Ghost", hi.Title);
        Assert.True(hi.HasCover);
        var cd = TagReader.Read(Path.Combine(lib, "Karnivool", "2026 In Verses", "02 Second.flac"));
        Assert.Equal((AudioCodec.Flac, 16, 44100), (cd.Codec, cd.BitDepth, cd.SampleRate));
        Assert.Equal(File.ReadAllBytes(mp3.Path), File.ReadAllBytes(Path.Combine(lib, "Karnivool", "2026 In Verses", "03 Third.mp3")));
    }

    [Fact]
    public async Task Never_overwrites_a_file_that_appears_after_planning()
    {
        var (_, lib, flac, _, _) = MakeSources();
        var plan = ImportPlanner.Plan([flac], lib, ImportMode.Copy, ImportQuality.Original, [], [lib]);
        var squatter = Path.Combine(lib, "Karnivool", "2026 In Verses", "01 Ghost.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(squatter)!);
        File.WriteAllText(squatter, "mine");

        var r = await new LibraryImporter(null).RunAsync(plan);

        Assert.Equal("mine", File.ReadAllText(squatter));
        Assert.EndsWith("01 Ghost (2).flac", r.Imported[0].Path);
    }

    [Fact]
    public async Task Stopping_keeps_finished_files_and_leaves_no_temp_files()
    {
        var (_, lib, flac, wav, mp3) = MakeSources();
        var plan = ImportPlanner.Plan([flac, wav, mp3], lib, ImportMode.Copy, ImportQuality.Original, [], [lib]);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgressCatcher(p => { if (p.Done == 1) cts.Cancel(); });

        var r = await new LibraryImporter(null).RunAsync(plan, progress, cts.Token);

        Assert.True(r.Cancelled);
        Assert.Single(r.Imported);
        Assert.Empty(Directory.GetFiles(lib, ".tortunes-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Only_safely_copied_originals_are_offered_for_deletion()
    {
        var (_, lib, flac, wav, mp3) = MakeSources();
        var plan = ImportPlanner.Plan([flac, wav, mp3], lib, ImportMode.Copy, ImportQuality.Original, [], [lib]);
        var r = await new LibraryImporter(null).RunAsync(plan);
        File.WriteAllText(r.Imported[1].Path, "damaged"); // a copy that no longer matches

        var deletable = LibraryImporter.DeletableOriginals(r, [lib]);

        Assert.Contains(flac.Path, deletable);
        Assert.DoesNotContain(wav.Path, deletable);
        Assert.Contains(mp3.Path, deletable);
    }

    // ---------- tags cleaned up before copying ----------

    [Fact]
    public void Names_come_from_the_cleaned_up_tags()
    {
        var src = T(title: "track01", artist: "Unknown", album: "", year: 0, track: 0);
        var edits = new Dictionary<string, TagChanges>
        {
            [PathUtil.Key(src.Path)] = new() { Title = "Ghost", Artist = "Karnivool", AlbumArtist = "Karnivool", Album = "In Verses", Year = 2026, TrackNo = 1 },
        };
        var plan = ImportPlanner.Plan([src], TestPaths.Win(@"C:\Music"), ImportMode.Copy, ImportQuality.Original, [], [TestPaths.Win(@"C:\Music")], _ => false, edits);
        Assert.Equal("Karnivool/2026 In Verses/01 Ghost.flac", plan.Items[0].DestRelPath);
        Assert.NotNull(plan.Items[0].Changes);
        Assert.Equal("track01", src.Title); // the source track itself isn't changed
    }

    [Fact]
    public void Cleaned_up_disc_numbers_decide_multi_disc_naming()
    {
        var a = T(path: TestPaths.Win(@"C:\In\1.flac"));
        var b = T(title: "Two", path: TestPaths.Win(@"C:\In\2.flac"));
        var edits = new Dictionary<string, TagChanges>
        {
            [PathUtil.Key(a.Path)] = new() { DiscNo = 1, DiscTotal = 2 },
            [PathUtil.Key(b.Path)] = new() { DiscNo = 2, DiscTotal = 2 },
        };
        var plan = ImportPlanner.Plan([a, b], TestPaths.Win(@"C:\Music"), ImportMode.Copy, ImportQuality.Original, [], [TestPaths.Win(@"C:\Music")], _ => false, edits);
        Assert.Equal("Karnivool/2026 In Verses/2-01 Two.flac", plan.Items[1].DestRelPath);
    }

    [Theory]
    [InlineData(ImportMode.Copy)]
    [InlineData(ImportMode.Convert)]
    public async Task Cleaned_up_tags_go_into_the_copies_and_never_the_originals(ImportMode mode)
    {
        var (_, lib, flac, wav, _) = MakeSources();
        var before = new[] { flac.Path, wav.Path }.ToDictionary(p => p, File.ReadAllBytes);
        var newCover = TestAudio.MakePng(_dir.Path, 200, "orange");
        var edits = new Dictionary<string, TagChanges>
        {
            [PathUtil.Key(flac.Path)] = new() { Title = "Ghost (feat. Someone)", Album = "Sound Awake", Year = 2009, Cover = newCover },
            [PathUtil.Key(wav.Path)] = new() { Album = "Sound Awake", Year = 2009, Cover = newCover },
        };
        var plan = ImportPlanner.Plan([flac, wav], lib, mode, ImportQuality.Original, [], [lib], edits: edits, writeFolderCover: true);

        var r = await new LibraryImporter(new Converter(TestAudio.Ffmpeg)).RunAsync(plan);

        Assert.Empty(r.Failed);
        var dir = Path.Combine(lib, "Karnivool", "2009 Sound Awake");
        var ghost = TagReader.Read(Path.Combine(dir, "01 Ghost (feat. Someone).flac"));
        Assert.Equal(("Ghost (feat. Someone)", "Sound Awake", 2009, "Karnivool"), (ghost.Title, ghost.Album, ghost.Year, ghost.Artist));
        Assert.Equal(Convert.ToHexStringLower(System.IO.Hashing.XxHash128.Hash(newCover)), ghost.CoverHash);
        Assert.True(File.Exists(Path.Combine(dir, mode == ImportMode.Convert ? "02 Second.flac" : "02 Second.wav")));
        Assert.True(File.Exists(Path.Combine(dir, "cover.jpg")));
        Assert.False(Directory.Exists(Path.Combine(lib, "Karnivool", "2026 In Verses")));
        foreach (var (p, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(p)); // originals untouched
    }

    [Fact]
    public async Task Edited_copies_still_count_as_safe_to_delete_the_original()
    {
        var (_, lib, flac, _, _) = MakeSources();
        var edits = new Dictionary<string, TagChanges> { [PathUtil.Key(flac.Path)] = new() { Title = "A much longer title than before" } };
        var plan = ImportPlanner.Plan([flac], lib, ImportMode.Copy, ImportQuality.Original, [], [lib], edits: edits);
        var r = await new LibraryImporter(null).RunAsync(plan);
        Assert.Contains(flac.Path, LibraryImporter.DeletableOriginals(r, [lib]));
    }

    private sealed class SyncProgressCatcher(Action<ImportProgress> onReport) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => onReport(value);
    }
}
