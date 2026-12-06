using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

/// <summary>Playlists and favorites follow the library disk between two simulated computers.</summary>
public class UserDataSyncTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;

    public UserDataSyncTests()
    {
        _lib = _dir.Sub("Disk", "Music");
        for (int i = 1; i <= 4; i++)
            TestAudio.Make(Path.Combine(_lib, $"0{i}.flac"), "flac", freq: 300 + i * 100, title: $"Song {i}", artist: "Band", album: "First", track: i);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class Machine(LibraryDb db, LibraryScanner scanner, IReadOnlyList<Models.LibraryRoot> roots, string name)
    {
        public LibraryDb Db => db;
        public LibraryScanner Scanner => scanner;
        public PlaylistRepository Playlists { get; } = new(db);
        public FavoritesRepository Favorites { get; } = new(db);
        public TrackRepository Tracks { get; } = new(db);
        public RemovedPathsRepository Removed { get; } = new(db);
        public PlayHistoryRepository Plays { get; } = new(db);

        public void Sync()
        {
            var folder = HomeFile.FolderOf(roots[0].Path);
            HomeSync.Sync(folder, name, new IdMapDomain(db, roots));
            HomeSync.Sync(folder, name, new PlaylistsDomain(db));
            HomeSync.Sync(folder, name, new FavoritesDomain(Favorites));
            HomeSync.Sync(folder, name, new RemovedDomain(db, roots));
            HomeSync.Sync(folder, name, new PlaysDomain(db));
        }

        public List<long> Ids(params int[] nums) => nums.Select(n => Tracks.GetAll().Single(t => t.RelPath.EndsWith($"0{n}.flac")).Id).ToList();
        public List<string> SongTitles(Playlist p) => Playlists.GetTracks(p.Id, Tracks.GetAll().ToDictionary(t => t.Id)).Select(t => t.Title).ToList();
    }

    private async Task<Machine> Connect(string name)
    {
        var db = new LibraryDb(_dir.Sub(name, "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        IdMapDomain.LoadHints(db, roots);
        var scanner = new LibraryScanner(db);
        await scanner.ScanAllAsync();
        return new Machine(db, scanner, roots, name);
    }

    [Fact]
    public async Task A_playlist_and_a_heart_made_on_one_computer_appear_on_the_other_in_order()
    {
        var pc = await Connect("pc");
        pc.Playlists.Create("Evening", pc.Ids(3, 1, 4));
        pc.Favorites.Set(FavoriteType.Track, pc.Tracks.GetAll().First().Uid, true);
        pc.Sync();

        var mac = await Connect("mac");
        mac.Sync();
        var list = Assert.Single(mac.Playlists.GetAll());
        Assert.Equal("Evening", list.Name);
        Assert.Equal(["Song 3", "Song 1", "Song 4"], mac.SongTitles(list));
        Assert.Equal(pc.Playlists.GetAll()[0].Uid, list.Uid);
        Assert.Single(mac.Favorites.GetAll());
    }

    [Fact]
    public async Task A_rename_a_change_and_a_deletion_all_travel_back_and_forth()
    {
        var pc = await Connect("pc");
        var keep = pc.Playlists.Create("Keep", pc.Ids(1));
        var drop = pc.Playlists.Create("Drop", pc.Ids(2));
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();

        await Task.Delay(20);
        var onMac = mac.Playlists.GetAll().Single(p => p.Name == "Keep");
        mac.Playlists.Rename(onMac.Id, "Kept");
        mac.Playlists.SetItems(onMac.Id, mac.Ids(4, 3));
        mac.Playlists.Delete(mac.Playlists.GetAll().Single(p => p.Name == "Drop").Id);
        mac.Sync();
        pc.Sync();

        var all = pc.Playlists.GetAll();
        var kept = Assert.Single(all);
        Assert.Equal("Kept", kept.Name);
        Assert.Equal(["Song 4", "Song 3"], pc.SongTitles(kept));
        pc.Sync(); mac.Sync();
        Assert.Single(mac.Playlists.GetAll()); // the deleted one did not come back
    }

    [Fact]
    public async Task Songs_the_disk_lists_but_this_computer_has_not_scanned_yet_are_not_lost()
    {
        var pc = await Connect("pc");
        pc.Playlists.Create("All", pc.Ids(1, 2, 3, 4));
        pc.Sync();

        // A computer that has scanned only part of the disk yet.
        var db = new LibraryDb(_dir.Sub("late", "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        var late = new Machine(db, new LibraryScanner(db), roots, "late");
        IdMapDomain.LoadHints(db, roots);
        late.Scanner.RefreshFiles([Path.Combine(_lib, "01.flac"), Path.Combine(_lib, "02.flac")]);
        late.Sync();
        Assert.Equal(2, late.Playlists.GetTrackIds(late.Playlists.GetAll()[0].Id).Count);

        await late.Scanner.ScanAllAsync();
        late.Sync();
        Assert.Equal(4, late.Playlists.GetTrackIds(late.Playlists.GetAll()[0].Id).Count);
        // and it never wrote the short version over the disk
        pc.Sync();
        Assert.Equal(4, pc.Playlists.GetTrackIds(pc.Playlists.GetAll()[0].Id).Count);
    }

    [Fact]
    public async Task Deleting_a_song_removes_it_from_the_disks_playlist_too()
    {
        var pc = await Connect("pc");
        pc.Playlists.Create("P", pc.Ids(1, 2));
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();
        await Task.Delay(20);
        mac.Scanner.RemoveFromLibrary([Path.Combine(_lib, "02.flac")], keepOut: false);
        mac.Sync();
        pc.Scanner.RemoveFromLibrary([Path.Combine(_lib, "02.flac")], keepOut: false); // (pc would see the file gone)
        pc.Sync();
        Assert.Equal(["Song 1"], pc.SongTitles(pc.Playlists.GetAll()[0]));
    }

    [Fact]
    public async Task Un_hearting_on_one_computer_reaches_the_other()
    {
        var pc = await Connect("pc");
        var uid = pc.Tracks.GetAll()[0].Uid;
        pc.Favorites.Set(FavoriteType.Track, uid, true, DateTime.UtcNow.AddMinutes(-5));
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();
        Assert.True(mac.Favorites.IsFavorite(FavoriteType.Track, uid));
        mac.Favorites.Set(FavoriteType.Track, uid, false);
        mac.Sync(); pc.Sync();
        Assert.False(pc.Favorites.IsFavorite(FavoriteType.Track, uid));
    }

    [Fact]
    public async Task Songs_kept_out_of_the_library_stay_out_on_the_other_computer_until_restored()
    {
        var pc = await Connect("pc");
        var gone = Path.Combine(_lib, "03.flac");
        pc.Scanner.RemoveFromLibrary([gone], keepOut: true);
        pc.Sync();

        var mac = await Connect("mac");   // scanned before it learned of the removal: the song is there...
        Assert.Equal(4, mac.Tracks.GetAll().Count);
        mac.Sync();                        // ...and the removal list is taken in
        await mac.Scanner.ScanAllAsync();  // so the next scan removes it and keeps it out
        Assert.Equal(3, mac.Tracks.GetAll().Count);
        Assert.Contains(PathUtil.Key(gone), mac.Removed.Keys());

        await Task.Delay(20);
        mac.Removed.Restore([gone]);
        mac.Sync(); pc.Sync();
        Assert.Empty(pc.Removed.Keys());
    }

    [Fact]
    public async Task Play_history_from_both_computers_is_combined_and_a_counted_play_counts_on_both()
    {
        var pc = await Connect("pc");
        var t1 = pc.Tracks.GetAll()[0]; var t2 = pc.Tracks.GetAll()[1];
        var p1 = pc.Plays.RecordStart(t1.Id, DateTime.UtcNow.AddHours(-2));
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();
        var m1 = mac.Tracks.GetAll().Single(t => t.Uid == t1.Uid);
        var m2 = mac.Tracks.GetAll().Single(t => t.Uid == t2.Uid);
        var counted = mac.Plays.RecordStart(m2.Id, DateTime.UtcNow.AddHours(-1));
        mac.Plays.MarkCounted(counted, m2.Id);
        pc.Plays.MarkCounted(p1, t1.Id);
        mac.Sync(); pc.Sync(); mac.Sync();

        Assert.Equal(2, pc.Plays.RecentlyPlayed().Count);
        Assert.Equal(2, mac.Plays.RecentlyPlayed().Count);
        Assert.Equal(2, pc.Plays.MostPlayed().Count);
        Assert.Equal(2, mac.Plays.MostPlayed().Count);
    }}
