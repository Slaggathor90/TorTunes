using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

/// <summary>Two computers (two databases) sharing one library folder must end up with the same ids.</summary>
public class IdMapTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;

    public IdMapTests()
    {
        _lib = _dir.Sub("Disk", "Music");
        for (int i = 1; i <= 3; i++)
            TestAudio.Make(Path.Combine(_lib, $"0{i}.flac"), "flac", freq: 300 + i * 100, title: $"Song {i}", artist: "Åsa Øst", album: "Første", track: i);
    }

    public void Dispose() => _dir.Dispose();

    private sealed record Machine(LibraryDb Db, LibraryScanner Scanner, IReadOnlyList<LibraryRoot> Roots)
    {
        public List<Track> Tracks() => new TrackRepository(Db).GetAll().OrderBy(t => t.RelPath, StringComparer.Ordinal).ToList();
        public HomeOutcome SyncIds(string name) => HomeSync.Sync(HomeFile.FolderOf(Roots[0].Path), name, new IdMapDomain(Db, Roots));
    }

    private async Task<Machine> Connect(string name, bool scan = true)
    {
        var db = new LibraryDb(_dir.Sub(name, "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        IdMapDomain.LoadHints(db, roots);
        var scanner = new LibraryScanner(db);
        if (scan) await scanner.ScanAllAsync();
        return new Machine(db, scanner, roots);
    }

    [Fact]
    public async Task A_second_computer_gets_the_same_ids_as_the_first()
    {
        var pc = await Connect("pc");
        pc.SyncIds("pc");
        var mac = await Connect("mac");
        var a = pc.Tracks(); var b = mac.Tracks();
        Assert.Equal(3, b.Count);
        Assert.Equal(a.Select(t => (t.Uid, t.AlbumUid, t.ArtistUid, t.AddedTicks)), b.Select(t => (t.Uid, t.AlbumUid, t.ArtistUid, t.AddedTicks)));
    }

    [Fact]
    public async Task Without_the_disk_file_each_computer_makes_its_own_ids()
    {
        var pc = await Connect("pc");
        var mac = await Connect("mac");
        Assert.NotEqual(pc.Tracks()[0].Uid, mac.Tracks()[0].Uid);
    }

    [Fact]
    public async Task A_computer_that_scanned_first_adopts_the_disks_ids_and_its_favorites_follow()
    {
        var pc = await Connect("pc");
        pc.SyncIds("pc");
        var mac = await Connect("mac", scan: false);
        IdMapDomain.LoadHints(mac.Db, mac.Roots.ToList()); // (no hints yet is the point below)
        mac.Db.Hints.Load([]);                              // the Mac scans before reading the disk
        await mac.Scanner.ScanAllAsync();
        var oldUid = mac.Tracks()[0].Uid;
        var favs = new FavoritesRepository(mac.Db);
        favs.Set(FavoriteType.Track, oldUid, true);

        Assert.Equal(HomeOutcome.Took, mac.SyncIds("mac"));

        var after = mac.Tracks();
        Assert.Equal(pc.Tracks().Select(t => t.Uid), after.Select(t => t.Uid));
        Assert.Equal(pc.Tracks().Select(t => t.AlbumUid).Distinct(), after.Select(t => t.AlbumUid).Distinct());
        Assert.True(favs.IsFavorite(FavoriteType.Track, after[0].Uid));
        Assert.False(favs.IsFavorite(FavoriteType.Track, oldUid));
    }

    [Fact]
    public async Task A_file_renamed_while_the_disk_was_away_keeps_its_id_by_audio()
    {
        var pc = await Connect("pc");
        pc.SyncIds("pc");
        var original = pc.Tracks().Single(t => t.RelPath.EndsWith("02.flac"));
        File.Move(Path.Combine(_lib, "02.flac"), Path.Combine(_lib, "Renamed.flac"));
        var mac = await Connect("mac");
        Assert.Equal(original.Uid, mac.Tracks().Single(t => t.RelPath.EndsWith("Renamed.flac")).Uid);
    }

    [Fact]
    public async Task The_same_library_copied_somewhere_else_keeps_its_ids()
    {
        var pc = await Connect("pc");
        pc.SyncIds("pc");
        // The library (with its .tortunes folder) now lives on another disk, deeper in the folder tree.
        var moved = _dir.Sub("Backup", "Old", "Deep", "Music");
        foreach (var f in Directory.EnumerateFiles(_lib, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(moved, Path.GetRelativePath(_lib, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        var db = new LibraryDb(_dir.Sub("elsewhere", "library.db"));
        var roots = new[] { new RootRepository(db).Add(moved) };
        IdMapDomain.LoadHints(db, roots);
        await new LibraryScanner(db).ScanAllAsync();
        Assert.Equal(pc.Tracks().Select(t => t.Uid), new TrackRepository(db).GetAll().OrderBy(t => t.RelPath, StringComparer.Ordinal).Select(t => t.Uid));
    }

    [Fact]
    public void Song_keys_do_not_depend_on_where_the_library_is_on_its_disk()
    {
        var onD = new LibraryRoot { Id = 1, Path = "D:/Music", VolumePath = "Music" };
        var onF = new LibraryRoot { Id = 1, Path = "F:/Backup/Music", VolumePath = "Backup/Music" };
        Assert.Equal(HomeKeys.Track(HomeKeys.BaseOf(onD, onD), "A/1.flac"), HomeKeys.Track(HomeKeys.BaseOf(onF, onF), "A/1.flac"));
        Assert.Equal("t|A/1.FLAC", HomeKeys.Track("", "A\\1.flac"));
    }

    [Fact]
    public void Ids_written_by_older_versions_under_the_disk_path_are_still_found()
    {
        var db = new LibraryDb(_dir.Sub("legacy", "library.db"));
        var uid = Guid.NewGuid().ToString("N");
        db.Hints.Load([new HomeItem(HomeKeys.Track("Music", "A/1.flac"), 1, false, $"{{\"uid\":\"{uid}\",\"hash\":\"\",\"added\":5}}")]);
        Assert.Equal(uid, db.Hints.ForTrack("", "Music", "A/1.flac", "")?.Uid);
        Assert.Null(db.Hints.ForTrack("", "Other", "A/1.flac", ""));
    }

    [Fact]
    public async Task Paths_that_differ_only_in_unicode_form_or_case_are_the_same_key()
    {
        var bs = ((char)92).ToString(); var ring = ((char)0x30A).ToString();
        Assert.Equal(HomeKeys.Track(bs + "Music", ((char)0xC5).ToString() + "sa" + bs + "a.flac"), HomeKeys.Track("/music/", "A" + ring + "sa/A.FLAC"));
        await Task.CompletedTask;
    }
}
