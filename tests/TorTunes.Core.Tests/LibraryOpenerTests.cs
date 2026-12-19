using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

public class LibraryOpenerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryRegistry _reg;

    public LibraryOpenerTests() => _reg = new LibraryRegistry(_dir.Sub("data"));
    public void Dispose() => _dir.Dispose();

    private string Music(string name)
    {
        var m = _dir.Sub("disk", name);
        TestAudio.Make(Path.Combine(m, "01.flac"), "flac", freq: 400, title: "One", artist: "Band", album: "First", track: 1);
        return m;
    }

    [Fact]
    public void New_library_makes_the_file_remembers_it_and_gives_it_its_own_database()
    {
        var m = Music("Music");
        var r = LibraryOpener.CreateIn(_reg, m, "My music");
        Assert.NotNull(r.Location);
        Assert.True(File.Exists(LibraryFile.PathIn(m)));
        Assert.Equal(Path.Combine(_reg.DataFolder, "libraries", r.Location!.Info.Id, "library.db"), r.Location.DbPath);
        Assert.Equal(r.Location.Info.Id, _reg.Last()!.Id);
    }

    [Fact]
    public void New_in_a_folder_that_has_a_library_opens_that_one_and_replaces_nothing()
    {
        var m = Music("Music");
        var first = LibraryOpener.CreateIn(_reg, m).Location!;
        var again = LibraryOpener.CreateIn(_reg, m).Location!;
        Assert.Equal(first.Info.Id, again.Info.Id);
    }

    [Fact]
    public void Two_libraries_never_share_a_database()
    {
        var a = LibraryOpener.CreateIn(_reg, Music("A")).Location!;
        var b = LibraryOpener.CreateIn(_reg, Music("B")).Location!;
        Assert.NotEqual(a.DbPath, b.DbPath);
        Assert.NotEqual(a.Info.Id, b.Info.Id);
        Assert.Equal(b.Info.Id, _reg.Last()!.Id);
    }

    [Fact]
    public void Startup_opens_the_library_from_last_time_and_asks_when_nothing_is_remembered()
    {
        Assert.Equal(StartKind.Choose, LibraryOpener.Start(_reg).Kind);
        var a = LibraryOpener.CreateIn(_reg, Music("A")).Location!;
        var s = LibraryOpener.Start(_reg);
        Assert.Equal(StartKind.Open, s.Kind);
        Assert.Equal(a.Info.Id, s.Location!.Info.Id);
    }

    [Fact]
    public void Startup_asks_to_locate_a_library_whose_file_is_gone_and_forgets_nothing()
    {
        var m = Music("A");
        var a = LibraryOpener.CreateIn(_reg, m).Location!;
        File.Delete(LibraryFile.PathIn(m));
        var s = LibraryOpener.Start(_reg);
        Assert.Equal(StartKind.NotFound, s.Kind);
        Assert.Equal(a.Info.Id, s.Missing!.Id);
        Assert.Equal(a.Info.Id, _reg.Last()!.Id);
    }

    [Fact]
    public void Opening_a_library_file_on_the_command_line_switches_to_it()
    {
        var a = LibraryOpener.CreateIn(_reg, Music("A")).Location!;
        var b = LibraryOpener.CreateIn(_reg, Music("B")).Location!;
        var s = LibraryOpener.Start(_reg, a.FilePath);
        Assert.Equal(a.Info.Id, s.Location!.Info.Id);
        Assert.Equal(a.Info.Id, _reg.Last()!.Id);
        Assert.Equal(2, _reg.List().Count);
        Assert.Equal(b.DbPath, _reg.Find(b.Info.Id)!.DbPath);
    }

    [Fact]
    public void A_damaged_library_file_is_not_opened_or_replaced()
    {
        var m = Music("A");
        File.WriteAllText(LibraryFile.PathIn(m), "garbage");
        Assert.Null(LibraryOpener.CreateIn(_reg, m).Location);
        Assert.Equal("garbage", File.ReadAllText(LibraryFile.PathIn(m)));
        Assert.Empty(_reg.List());
    }

    [Fact]
    public async Task The_library_found_on_another_path_keeps_all_its_songs_and_ids()
    {
        var m = Music("Music");
        var loc = LibraryOpener.CreateIn(_reg, m).Location!;
        var db = new LibraryDb(loc.DbPath);
        new RootRepository(db).SetLibraryFolder(loc.Folder);
        await new LibraryScanner(db).ScanAllAsync();
        var before = new TrackRepository(db).GetAll().Select(t => (t.Uid, t.RelPath)).ToList();
        Assert.Single(before);

        // The same library on a backup disk: the file's folder is somewhere else now.
        var backup = _dir.Sub("backup", "deep", "Music");
        Directory.CreateDirectory(backup);
        foreach (var f in Directory.GetFiles(m)) File.Copy(f, Path.Combine(backup, Path.GetFileName(f)));
        Directory.Delete(m, true);
        var moved = LibraryOpener.Open(_reg, LibraryFile.PathIn(backup)).Location!;
        Assert.Equal(loc.DbPath, moved.DbPath);

        var db2 = new LibraryDb(moved.DbPath);
        var root = new RootRepository(db2).SetLibraryFolder(moved.Folder)!;
        Assert.Equal(PathUtil.Normalize(backup), root.Path);
        var result = await new LibraryScanner(db2).ScanAllAsync();
        Assert.Equal(0, result.Added);
        Assert.Equal(0, result.Removed);
        Assert.Equal(before, new TrackRepository(db2).GetAll().Select(t => (t.Uid, t.RelPath)).ToList());
    }

    [Fact]
    public async Task A_folder_that_shows_no_songs_does_not_empty_the_library()
    {
        var m = Music("Music");
        var db = new LibraryDb(_dir.Sub("db", "x.db"));
        new RootRepository(db).Add(m);
        var scanner = new LibraryScanner(db);
        await scanner.ScanAllAsync();
        File.Delete(Path.Combine(m, "01.flac")); // as if the share answered with an empty folder
        var r = await scanner.ScanAllAsync();
        Assert.Equal(0, r.Removed);
        Assert.Single(new TrackRepository(db).GetAll());
    }

    [Fact]
    public void The_list_of_remembered_libraries_survives_a_damaged_file()
    {
        LibraryOpener.CreateIn(_reg, Music("A"));
        File.WriteAllText(Path.Combine(_reg.DataFolder, LibraryRegistry.FileName), "{ nope");
        Assert.Empty(_reg.List());
        Assert.True(File.Exists(Path.Combine(_reg.DataFolder, LibraryRegistry.FileName + ".damaged")));
    }
}

public class LegacyLibraryTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task An_existing_library_gets_its_file_keeps_its_database_and_nothing_else_changes()
    {
        var music = _dir.Sub("disk", "Music");
        TestAudio.Make(Path.Combine(music, "01.flac"), "flac", freq: 400, title: "One", artist: "Band", album: "First", track: 1);
        var oldDb = _dir.Sub("data", "library.db");
        var db = new LibraryDb(oldDb);
        new RootRepository(db).Add(music);
        await new LibraryScanner(db).ScanAllAsync();
        var uid = new TrackRepository(db).GetAll().Single().Uid;
        var songBefore = (File.GetLastWriteTimeUtc(Path.Combine(music, "01.flac")), new FileInfo(Path.Combine(music, "01.flac")).Length);

        var reg = new LibraryRegistry(_dir.Sub("data"), oldDb);
        var s = LibraryOpener.Start(reg);

        Assert.Equal(StartKind.Open, s.Kind);
        Assert.Equal(oldDb, s.Location!.DbPath);                       // the same database, not a copy
        Assert.True(File.Exists(LibraryFile.PathIn(music)));            // the file was added
        Assert.True(File.Exists(oldDb + ".before-library-file.bak"));   // with a safety copy first
        Assert.Equal(uid, new TrackRepository(new LibraryDb(s.Location.DbPath)).GetAll().Single().Uid);
        Assert.Equal(songBefore, (File.GetLastWriteTimeUtc(Path.Combine(music, "01.flac")), new FileInfo(Path.Combine(music, "01.flac")).Length));
        // Next start: straight from the list.
        Assert.Equal(s.Location.Info.Id, LibraryOpener.Start(reg).Location!.Info.Id);
    }

    [Fact]
    public async Task An_old_library_whose_disk_is_away_asks_instead_of_guessing()
    {
        var music = _dir.Sub("disk", "Music");
        TestAudio.Make(Path.Combine(music, "01.flac"), "flac", freq: 400, title: "One", artist: "Band", album: "First", track: 1);
        var oldDb = _dir.Sub("data", "library.db");
        var db = new LibraryDb(oldDb);
        new RootRepository(db).Add(music);
        await new LibraryScanner(db).ScanAllAsync();
        Directory.Delete(music, true);

        var s = LibraryOpener.Start(new LibraryRegistry(_dir.Sub("data"), oldDb));

        Assert.Equal(StartKind.Choose, s.Kind);
        Assert.Contains("isn't connected", s.Message);
        Assert.Single(new TrackRepository(new LibraryDb(oldDb)).GetAll()); // songs kept
    }
}
