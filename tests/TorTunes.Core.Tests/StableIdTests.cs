using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.Core.Tests;

/// <summary>Stable ids for tracks, albums, artists and playlists (JM21-PLAN step 1, SYNC-FORMAT "IDs").</summary>
public class StableIdTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly TagEditService _edits;
    private readonly string _lib;

    public StableIdTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        _scanner = new LibraryScanner(_db);
        _tracks = new TrackRepository(_db);
        _edits = new TagEditService(_scanner);
        _lib = _dir.Sub("Music");
        new RootRepository(_db).Add(_lib);
    }

    public void Dispose() => _dir.Dispose();

    /// <summary>Three songs on one album by one artist, scanned.</summary>
    private async Task<List<Track>> AlbumOfThree()
    {
        for (int i = 1; i <= 3; i++)
            TestAudio.Make(Path.Combine(_lib, $"0{i}.flac"), "flac", freq: 300 + i * 100, title: $"Song {i}", artist: "Band", album: "First", track: i);
        await _scanner.ScanAllAsync();
        return All();
    }

    private List<Track> All() => _tracks.GetAll().OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

    [Fact]
    public async Task Every_track_album_and_artist_gets_a_prefixed_id()
    {
        var t = await AlbumOfThree();
        Assert.All(t, x => Assert.Matches("^t_[0-9a-f]{32}$", x.Uid));
        Assert.All(t, x => Assert.Matches("^al_[0-9a-f]{32}$", x.AlbumUid));
        Assert.All(t, x => Assert.Matches("^ar_[0-9a-f]{32}$", x.ArtistUid));
        Assert.Equal(3, t.Select(x => x.Uid).Distinct().Count());
        Assert.Single(t.Select(x => x.AlbumUid).Distinct());
        Assert.Single(t.Select(x => x.ArtistUid).Distinct());
    }

    [Fact]
    public async Task Rescan_keeps_all_ids()
    {
        var before = await AlbumOfThree();
        await _scanner.ScanAllAsync(force: true);
        var after = All();
        Assert.Equal(before.Select(t => (t.Uid, t.AlbumUid, t.ArtistUid)), after.Select(t => (t.Uid, t.AlbumUid, t.ArtistUid)));
    }

    [Fact]
    public async Task Renaming_the_whole_album_keeps_its_id()
    {
        var before = await AlbumOfThree();
        var r = await _edits.ApplyAsync(before, new TagChanges { Album = "First (Remastered)" });
        Assert.Empty(r.Errors);
        var after = All();
        Assert.All(after, t => Assert.Equal("First (Remastered)", t.Album));
        Assert.All(after, t => Assert.Equal(before[0].AlbumUid, t.AlbumUid));
        Assert.All(after, t => Assert.Equal(before[0].ArtistUid, t.ArtistUid));
        Assert.Equal(before.Select(t => t.Uid), after.Select(t => t.Uid));
    }

    [Fact]
    public async Task Renaming_the_artist_keeps_artist_and_album_ids()
    {
        var before = await AlbumOfThree();
        await _edits.ApplyAsync(before, new TagChanges { Artist = "The Band" });
        var after = All();
        Assert.All(after, t => Assert.Equal("The Band", t.Artist));
        Assert.All(after, t => Assert.Equal(before[0].ArtistUid, t.ArtistUid));
        Assert.All(after, t => Assert.Equal(before[0].AlbumUid, t.AlbumUid));
    }

    [Fact]
    public async Task Moving_one_track_to_another_album_moves_only_that_track()
    {
        var before = await AlbumOfThree();
        await _edits.ApplyAsync([before[0]], new TagChanges { Album = "Singles" });
        var after = All();
        Assert.NotEqual(before[0].AlbumUid, after[0].AlbumUid);
        Assert.Equal(before[1].AlbumUid, after[1].AlbumUid);
        Assert.Equal(before[2].AlbumUid, after[2].AlbumUid);
        Assert.Equal(before[0].ArtistUid, after[0].ArtistUid); // same artist
        Assert.Equal(before[0].Uid, after[0].Uid);

        // A second track joining "Singles" joins the same group.
        await _edits.ApplyAsync([after[1]], new TagChanges { Album = "Singles" });
        var again = All();
        Assert.Equal(again[0].AlbumUid, again[1].AlbumUid);
        Assert.Equal(before[2].AlbumUid, again[2].AlbumUid);
    }

    [Fact]
    public async Task Renaming_an_album_onto_an_existing_album_joins_it()
    {
        var before = await AlbumOfThree();
        await _edits.ApplyAsync([before[0]], new TagChanges { Album = "Second" });
        var second = All()[0].AlbumUid;
        await _edits.ApplyAsync(All().Skip(1).ToList(), new TagChanges { Album = "Second" });
        Assert.All(All(), t => Assert.Equal(second, t.AlbumUid));
    }

    [Fact]
    public async Task A_file_moved_outside_the_app_keeps_its_track_id()
    {
        var before = await AlbumOfThree();
        var moved = Path.Combine(_lib, "Sub", "renamed.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(before[0].Path, moved);
        await _scanner.ScanAllAsync();
        var t = _tracks.GetByPath(moved)!;
        Assert.Equal(before[0].Uid, t.Uid);
        Assert.Equal(before[0].AlbumUid, t.AlbumUid);
        Assert.Equal(3, _tracks.Count());
    }

    [Fact]
    public async Task A_file_renamed_while_watched_keeps_its_track_id()
    {
        var before = await AlbumOfThree();
        var moved = Path.Combine(_lib, "renamed.flac");
        File.Move(before[0].Path, moved);
        // The watcher reports the old name gone and the new one created, possibly in separate batches.
        _scanner.RefreshFiles([before[0].Path]);
        _scanner.RefreshFiles([moved]);
        Assert.Equal(before[0].Uid, _tracks.GetByPath(moved)!.Uid);
    }

    [Fact]
    public async Task Upgrading_an_older_database_gives_existing_songs_and_playlists_ids()
    {
        await AlbumOfThree();
        TestAudio.Make(Path.Combine(_lib, "other.flac"), "flac", title: "Solo", artist: "Someone", album: "Else");
        await _scanner.ScanAllAsync();
        new PlaylistRepository(_db).Create("Old list");
        // Turn the database back into a version 7 one, as it was before ids existed.
        using (var c = _db.Open())
            Dapper.SqlMapper.Execute(c, """
                DROP INDEX ix_tracks_uid;
                ALTER TABLE tracks DROP COLUMN uid; ALTER TABLE tracks DROP COLUMN album_uid; ALTER TABLE tracks DROP COLUMN artist_uid;
                ALTER TABLE playlists DROP COLUMN uid; DROP TABLE albums; DROP TABLE artists;
                PRAGMA user_version = 7;
                """);

        var upgraded = new LibraryDb(_db.FilePath);
        var t = new TrackRepository(upgraded).GetAll();
        Assert.Equal(4, t.Select(x => x.Uid).Distinct().Count());
        Assert.All(t, x => Assert.StartsWith("t_", x.Uid));
        Assert.Equal(2, t.Select(x => x.AlbumUid).Distinct().Count());
        Assert.Equal(2, t.Select(x => x.ArtistUid).Distinct().Count());
        Assert.StartsWith("pl_", new PlaylistRepository(upgraded).GetAll().Single().Uid);
    }

    [Fact]
    public void Playlists_get_a_prefixed_id_that_stays()
    {
        var repo = new PlaylistRepository(_db);
        var p = repo.Create("Late night");
        Assert.Matches("^pl_[0-9a-f]{32}$", p.Uid);
        repo.Rename(p.Id, "Later night");
        Assert.Equal(p.Uid, repo.Get(p.Id)!.Uid);
    }
}
