using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

public class LibraryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly RootRepository _roots;
    private readonly TrackRepository _tracks;
    private readonly LibraryScanner _scanner;

    public LibraryTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        _roots = new RootRepository(_db);
        _tracks = new TrackRepository(_db);
        _scanner = new LibraryScanner(_db);
    }

    public void Dispose() => _dir.Dispose();

    private string MakeLibrary()
    {
        var lib = _dir.Sub("Music");
        TestAudio.Make(Path.Combine(lib, "Artist A", "Album 1", "01.flac"), "flac", title: "One", artist: "Artist A", album: "Album 1", track: 1);
        TestAudio.Make(Path.Combine(lib, "Artist A", "Album 1", "02.flac"), "flac", title: "Two", artist: "Artist A", album: "Album 1", track: 2);
        TestAudio.Make(Path.Combine(lib, "Artist B", "Single", "01.mp3"), "mp3", title: "Three", artist: "Artist B", album: "Single", track: 1);
        File.WriteAllText(Path.Combine(lib, "Artist A", "Album 1", "notes.txt"), "not audio");
        return lib;
    }

    [Fact]
    public void Nested_roots_are_rejected_both_ways()
    {
        var lib = _dir.Sub("Music");
        Directory.CreateDirectory(Path.Combine(lib, "Sub"));
        _roots.Add(lib);
        Assert.Throws<NestedRootException>(() => _roots.Add(Path.Combine(lib, "Sub")));

        var other = _dir.Sub("Other", "Inner");
        Directory.CreateDirectory(other);
        _roots.Add(other);
        Assert.Throws<NestedRootException>(() => _roots.Add(_dir.Sub("Other")));
    }

    [Fact]
    public void Re_adding_a_root_with_different_spelling_does_not_duplicate()
    {
        var lib = MakeLibrary();
        var a = _roots.Add(lib);
        var b = _roots.Add(lib.ToUpperInvariant() + "\\");
        Assert.Equal(a.Id, b.Id);
        Assert.Single(_roots.GetAll());
    }

    [Fact]
    public async Task Scan_reads_tags_and_ignores_non_audio()
    {
        var lib = MakeLibrary();
        _roots.Add(lib);
        var r = await _scanner.ScanAllAsync();
        Assert.Equal(3, r.Added);
        Assert.Empty(r.Errors);

        var one = _tracks.GetAll().Single(t => t.Title == "One");
        Assert.Equal("Artist A", one.Artist);
        Assert.Equal("Album 1", one.Album);
        Assert.Equal(1, one.TrackNo);
        Assert.Equal(AudioCodec.Flac, one.Codec);
        Assert.Equal(16, one.BitDepth);
        Assert.Equal(44100, one.SampleRate);
        Assert.Equal("Artist A/Album 1/01.flac", one.RelPath);
        Assert.InRange(one.DurationMs, 900, 1100);
    }

    [Fact]
    public async Task Rescan_and_re_add_never_create_duplicates()
    {
        var lib = MakeLibrary();
        var root = _roots.Add(lib);
        await _scanner.ScanAllAsync();
        Assert.Equal(3, _tracks.Count());

        var r2 = await _scanner.ScanAllAsync();
        Assert.Equal(0, r2.Added);
        Assert.Equal(3, r2.Unchanged);

        await _scanner.ScanAllAsync(force: true);
        Assert.Equal(3, _tracks.Count());

        // Remove and add the root again
        _roots.Remove(root.Id);
        Assert.Equal(0, _tracks.Count());
        _roots.Add(lib);
        await _scanner.ScanAllAsync();
        Assert.Equal(3, _tracks.Count());

        // Re-add with a different spelling and rescan
        _roots.Add(lib.ToLowerInvariant());
        await _scanner.ScanAllAsync(force: true);
        Assert.Equal(3, _tracks.Count());
    }

    [Fact]
    public async Task Rescan_picks_up_changes_and_deletions()
    {
        var lib = MakeLibrary();
        _roots.Add(lib);
        await _scanner.ScanAllAsync();

        var two = Path.Combine(lib, "Artist A", "Album 1", "02.flac");
        var hashBefore = _tracks.GetByPath(two)!.AudioHash;
        var tagHashBefore = _tracks.GetByPath(two)!.TagHash;
        TestAudio.SetTags(two, t => t.Title = "Two (edited)");
        File.Delete(Path.Combine(lib, "Artist B", "Single", "01.mp3"));

        var r = await _scanner.ScanAllAsync();
        Assert.Equal(1, r.Updated);
        Assert.Equal(1, r.Removed);
        var edited = _tracks.GetByPath(two)!;
        Assert.Equal("Two (edited)", edited.Title);
        Assert.Equal(hashBefore, edited.AudioHash);
        Assert.NotEqual(tagHashBefore, edited.TagHash);
        Assert.Equal(2, _tracks.Count());
    }

    [Fact]
    public async Task Unavailable_library_folder_keeps_its_songs()
    {
        var lib = MakeLibrary();
        _roots.Add(lib);
        await _scanner.ScanAllAsync();
        var moved = lib + "_unplugged";
        Directory.Move(lib, moved); // simulates the drive being disconnected
        var r = await _scanner.ScanAllAsync();
        Assert.Equal(0, r.Removed);
        Assert.Single(r.Errors);
        Assert.Equal(3, _tracks.Count());
        Directory.Move(moved, lib);
        r = await _scanner.ScanAllAsync();
        Assert.Equal(3, r.Unchanged);
    }

    [Fact]
    public async Task Scanning_never_modifies_masters()
    {
        var lib = MakeLibrary();
        var files = Directory.GetFiles(lib, "*", SearchOption.AllDirectories);
        var before = files.ToDictionary(f => f, f => (File.GetLastWriteTimeUtc(f), File.ReadAllBytes(f)));
        _roots.Add(lib);
        await _scanner.ScanAllAsync(force: true);
        foreach (var f in files)
        {
            Assert.Equal(before[f].Item1, File.GetLastWriteTimeUtc(f));
            Assert.Equal(before[f].Item2, File.ReadAllBytes(f));
        }
    }

    [Fact]
    public async Task Watcher_picks_up_new_and_deleted_files()
    {
        var lib = MakeLibrary();
        _roots.Add(lib);
        await _scanner.ScanAllAsync();
        using var watcher = new LibraryWatcher(_db, _scanner, TimeSpan.FromMilliseconds(200));
        watcher.Restart();

        var tmp = TestAudio.Make(_dir.Sub("staging", "new.flac"), "flac", title: "New");
        File.Move(tmp, Path.Combine(lib, "Artist B", "Single", "02.flac"));
        File.Delete(Path.Combine(lib, "Artist A", "Album 1", "01.flac"));

        await WaitUntil(() => _tracks.GetAll().Any(t => t.Title == "New") && _tracks.Count() == 3);
        Assert.DoesNotContain(_tracks.GetAll(), t => t.Title == "One");
    }

    private static async Task WaitUntil(Func<bool> cond, int timeoutMs = 10000)
    {
        var start = Environment.TickCount64;
        while (!cond())
        {
            if (Environment.TickCount64 - start > timeoutMs) Assert.Fail("Timed out waiting for condition");
            await Task.Delay(100);
        }
    }
}
