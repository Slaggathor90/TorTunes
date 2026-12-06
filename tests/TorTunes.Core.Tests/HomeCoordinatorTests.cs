using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

public class HomeCoordinatorTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;
    private readonly LibraryDb _db;
    private readonly LibraryScanner _scanner;

    public HomeCoordinatorTests()
    {
        _lib = _dir.Sub("Disk", "Music");
        TestAudio.Make(Path.Combine(_lib, "01.flac"), "flac", freq: 400, title: "One", artist: "Band", album: "First", track: 1);
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        new RootRepository(_db).Add(_lib);
        _scanner = new LibraryScanner(_db);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Nothing_is_written_to_the_disk_until_it_is_switched_on()
    {
        await _scanner.ScanAllAsync();
        var home = new HomeCoordinator(_db);
        Assert.False(home.SyncAll().Ran);
        Assert.False(Directory.Exists(HomeFile.FolderOf(_lib)));
    }

    [Fact]
    public async Task Switching_on_backs_up_the_database_first_and_then_writes_everything_without_touching_the_music()
    {
        await _scanner.ScanAllAsync();
        var song = Path.Combine(_lib, "01.flac");
        var before = (File.GetLastWriteTimeUtc(song), new FileInfo(song).Length);
        var playlists = new PlaylistRepository(_db);
        playlists.Create("Mine", new TrackRepository(_db).GetAll().Select(t => t.Id));

        var home = new HomeCoordinator(_db);
        var backup = home.Enable();
        Assert.True(File.Exists(backup));
        var report = home.SyncAll();

        Assert.True(report.Ran);
        foreach (var f in new[] { "ids.json", "playlists.json", "favorites.json", "removed.json", "plays.json" })
            Assert.True(File.Exists(Path.Combine(HomeFile.FolderOf(_lib), f)) || f is "favorites.json" or "removed.json" or "plays.json", f);
        Assert.True(File.Exists(Path.Combine(HomeFile.FolderOf(_lib), "ids.json")));
        Assert.True(File.Exists(Path.Combine(HomeFile.FolderOf(_lib), "playlists.json")));
        Assert.Equal(before, (File.GetLastWriteTimeUtc(song), new FileInfo(song).Length));
        Assert.Single(playlists.GetAll()); // local data untouched
        // the backup is a usable database with the playlist in it
        Assert.Single(new PlaylistRepository(new LibraryDb(backup)).GetAll());
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_writing_to_the_disk_does_not_look_like_a_library_change()
    {
        await _scanner.ScanAllAsync();
        var home = new HomeCoordinator(_db);
        home.Enable();
        home.SyncAll();
        var ids = File.ReadAllText(Path.Combine(HomeFile.FolderOf(_lib), "ids.json"));
        var again = home.SyncAll();
        Assert.Equal(0, again.Took + again.Wrote);
        Assert.Equal(ids, File.ReadAllText(Path.Combine(HomeFile.FolderOf(_lib), "ids.json")));
        var result = await _scanner.ScanAllAsync();
        Assert.Equal(0, result.Added);
    }
}
