using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

public class PlaylistTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void M3u8_round_trip_with_relative_paths_and_extinf()
    {
        var music = _dir.Sub("Music");
        var a = Path.Combine(music, "Artist", "Album", "01 Song.flac");
        var b = Path.Combine(music, "Ärtist", "Ålbum", "02 Sång.mp3");
        var t = new Track { Title = "Song", Artist = "Artist", DurationMs = 61_400, Path = a };
        var text = M3u8.Write([(a, t), (b, null)], relativeTo: Path.Combine(music, "Playlists"));
        Assert.Equal("#EXTM3U\n#EXTINF:61,Artist - Song\n../Artist/Album/01 Song.flac\n../Ärtist/Ålbum/02 Sång.mp3\n", text);

        var parsed = M3u8.Parse(text, Path.Combine(music, "Playlists"));
        Assert.Equal([a, b], parsed.Select(e => e.Path));
        Assert.Equal(61, parsed[0].DurationSeconds);
        Assert.Equal("Artist - Song", parsed[0].Title);
    }

    [Fact]
    public void Parse_handles_absolute_windows_paths_file_urls_and_comments()
    {
        if (!OperatingSystem.IsWindows()) return; // drive letters and backslashes only mean something on Windows
        var text = "\uFEFF#EXTM3U\r\n# a comment\r\nC:\\Music\\a.flac\r\nfile:///C:/Music/b%20c.flac\r\n\r\n";
        var e = M3u8.Parse(text, TestPaths.Win(@"D:\Lists"));
        Assert.Equal([TestPaths.Win(@"C:\Music\a.flac"), TestPaths.Win(@"C:\Music\b c.flac")], e.Select(x => x.Path));
    }

    [Fact]
    public void Parse_keeps_the_leading_slash_of_mac_file_urls_and_paths()
    {
        if (OperatingSystem.IsWindows()) return;
        var e = M3u8.Parse("file:///Users/tor/Music/b%20c.flac\n/Volumes/Music/a.flac\n", "/Volumes/Lists");
        Assert.Equal(["/Users/tor/Music/b c.flac", "/Volumes/Music/a.flac"], e.Select(x => x.Path));
    }

    [Fact]
    public void Load_falls_back_from_utf8_for_old_m3u_files()
    {
        if (!OperatingSystem.IsWindows()) return; // the test file holds a Windows path
        var f = _dir.Sub("old.m3u");
        File.WriteAllBytes(f, [.. "C:\\M\\Bj"u8.ToArray(), 0xF6, .. "rk.mp3\n"u8.ToArray()]); // "Björk" in Latin-1
        Assert.Equal(@"C:\M\Björk.mp3", M3u8.Load(f).Single().Path);
    }

    [Fact]
    public void Repository_keeps_order_and_unique_names()
    {
        var db = new LibraryDb(_dir.Sub("db", "l.db"));
        var root = new RootRepository(db).Add(_dir.Sub("Music"));
        var tracks = new TrackRepository(db);
        var list = Enumerable.Range(1, 3).Select(i => new Track { RootId = root.Id, Path = _dir.Sub("Music", $"{i}.flac"), RelPath = $"{i}.flac", Title = $"T{i}" }).ToList();
        tracks.Upsert(list);

        var repo = new PlaylistRepository(db);
        var p = repo.Create("Road trip", [list[2].Id, list[0].Id]);
        var p2 = repo.Create("Road trip");
        Assert.Equal("Road trip 2", p2.Name);
        repo.AddTracks(p.Id, [list[1].Id]);
        var byId = tracks.GetAll().ToDictionary(t => t.Id);
        Assert.Equal(["T3", "T1", "T2"], repo.GetTracks(p.Id, byId).Select(t => t.Title));
        Assert.Equal(3, repo.Get(p.Id)!.Count);

        // Deleting a track removes it from playlists.
        tracks.DeleteByPaths([list[0].Path]);
        Assert.Equal(["T3", "T2"], repo.GetTracks(p.Id, tracks.GetAll().ToDictionary(t => t.Id)).Select(t => t.Title));
    }
}
