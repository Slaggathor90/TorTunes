using TorTunes.Core.Data;
using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

/// <summary>Deleting songs from the library (the files themselves are handled by the app, via the Recycle Bin).</summary>
public class RemoveFromLibraryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly TrackRepository _tracks;
    private readonly LibraryScanner _scanner;
    private readonly RemovedPathsRepository _removed;
    private readonly string _one, _two, _three;

    public RemoveFromLibraryTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        _tracks = new TrackRepository(_db);
        _scanner = new LibraryScanner(_db);
        _removed = new RemovedPathsRepository(_db);
        var lib = _dir.Sub("Music");
        _one = Path.Combine(lib, "Artist A", "Album 1", "01.flac");
        _two = Path.Combine(lib, "Artist A", "Album 1", "02.flac");
        _three = Path.Combine(lib, "Artist B", "Single", "01.mp3");
        TestAudio.Make(_one, "flac", title: "One", artist: "Artist A", album: "Album 1", track: 1);
        TestAudio.Make(_two, "flac", title: "Two", artist: "Artist A", album: "Album 1", track: 2);
        TestAudio.Make(_three, "mp3", title: "Three", artist: "Artist B", album: "Single", track: 1);
        new RootRepository(_db).Add(lib);
        _scanner.ScanAllAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _dir.Dispose();

    private string[] Titles() => _tracks.GetAll().Select(t => t.Title).Order().ToArray();

    [Fact]
    public async Task Kept_files_stay_out_of_the_library_after_rescans_and_watcher_events()
    {
        _scanner.RemoveFromLibrary([_one, _two], keepOut: true);
        Assert.Equal(["Three"], Titles());
        Assert.True(File.Exists(_one)); // the files themselves are never touched

        await _scanner.ScanAllAsync();
        await _scanner.ScanAllAsync(force: true);
        _scanner.RefreshFiles([_one, Path.GetDirectoryName(_two)!]); // what the folder watcher does
        Assert.Equal(["Three"], Titles());
        Assert.Equal(2, _removed.Count());
    }

    [Fact]
    public async Task Restore_lets_kept_files_back_in()
    {
        _scanner.RemoveFromLibrary([_one, _two], keepOut: true);
        var back = _removed.RestoreAll();
        Assert.Equal(2, back.Count);
        await _scanner.ScanAllAsync();
        Assert.Equal(["One", "Three", "Two"], Titles());
        Assert.Equal(0, _removed.Count());
    }

    [Fact]
    public void Restoring_one_path_lets_only_that_file_back()
    {
        _scanner.RemoveFromLibrary([_one, _two], keepOut: true);
        _removed.Restore([_one]); // e.g. imported to the same place again
        _scanner.RefreshFiles([_one, _two]);
        Assert.Equal(["One", "Three"], Titles());
    }

    [Fact]
    public void Removing_takes_songs_out_of_playlists_and_play_history()
    {
        var all = _tracks.GetAll();
        var one = all.Single(t => t.Title == "One");
        var three = all.Single(t => t.Title == "Three");
        var playlists = new PlaylistRepository(_db);
        var list = playlists.Create("Mix", [one.Id, three.Id]);
        var history = new PlayHistoryRepository(_db);
        history.MarkCounted(history.RecordStart(one.Id, DateTime.UtcNow), one.Id);

        _scanner.RemoveFromLibrary([_one], keepOut: true);

        Assert.Equal(["Three"], playlists.GetTracks(list.Id, _tracks.GetAll().ToDictionary(t => t.Id)).Select(t => t.Title));
        Assert.Empty(history.RecentlyPlayed());
    }

    [Fact]
    public void Raises_library_changed()
    {
        int changed = 0;
        _scanner.LibraryChanged += (_, _) => changed++;
        _scanner.RemoveFromLibrary([_three], keepOut: false);
        Assert.Equal(1, changed);
        Assert.Equal(["One", "Two"], Titles());
        Assert.Equal(0, _removed.Count()); // not kept out: nothing remembered
    }
}
