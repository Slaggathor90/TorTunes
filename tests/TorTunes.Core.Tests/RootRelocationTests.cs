using TorTunes.Core.Data;
using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

/// <summary><see cref="Volumes.Locator"/> is shared, so these tests don't run alongside others.</summary>
[CollectionDefinition("Volumes", DisableParallelization = true)]
public sealed class VolumesCollection;

/// <summary>Library folders follow their disk when its drive letter changes.</summary>
[Collection("Volumes")]
public class RootRelocationTests : IDisposable
{
    /// <summary>A pretend disk "vol1", currently mounted at <see cref="Mount"/> (null = unplugged).</summary>
    private sealed class FakeLocator : IVolumeLocator
    {
        public string? Mount { get; set; }

        public string? IdOf(string path) =>
            Mount != null && PathUtil.IsSameOrInside(PathUtil.Normalize(path), Mount) ? "vol1" : null;

        public string? RootOf(string volumeId) => volumeId == "vol1" ? Mount : null;
    }

    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly RootRepository _roots;
    private readonly TrackRepository _tracks;
    private readonly LibraryScanner _scanner;
    private readonly FakeLocator _locator = new();

    public RootRelocationTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "library.db"));
        _roots = new RootRepository(_db);
        _tracks = new TrackRepository(_db);
        _scanner = new LibraryScanner(_db);
        Volumes.Locator = _locator;
    }

    public void Dispose()
    {
        Volumes.Locator = null;
        _dir.Dispose();
    }

    private string MakeDisk(string name)
    {
        var disk = _dir.Sub(name);
        TestAudio.Make(Path.Combine(disk, "Music", "Artist", "Album", "01.flac"), "flac", title: "One", artist: "Artist", album: "Album", track: 1);
        TestAudio.Make(Path.Combine(disk, "Music", "Artist", "Album", "02.flac"), "flac", title: "Two", artist: "Artist", album: "Album", track: 2);
        return disk;
    }

    [Fact]
    public void Adding_a_folder_remembers_its_disk()
    {
        var disk = MakeDisk("DiskD");
        _locator.Mount = disk;
        var root = _roots.Add(Path.Combine(disk, "Music"));
        Assert.Equal("vol1", root.VolumeId);
        Assert.Equal("Music", root.VolumePath);
        Assert.Equal("vol1", _roots.GetAll().Single().VolumeId);
    }

    [Fact]
    public async Task A_new_drive_letter_moves_the_folder_and_keeps_the_songs()
    {
        var oldDisk = MakeDisk("DiskD");
        _locator.Mount = oldDisk;
        var root = _roots.Add(Path.Combine(oldDisk, "Music"));
        await _scanner.ScanAllAsync();
        var before = _tracks.GetAll().OrderBy(t => t.RelPath).ToList();
        Assert.Equal(2, before.Count);

        // The disk comes back as another letter.
        var newDisk = _dir.Sub("DiskF");
        Directory.Move(oldDisk, newDisk);
        _locator.Mount = newDisk;
        IReadOnlyList<RootMove>? moved = null;
        _scanner.RootsMoved += (_, m) => moved = m;

        var r = await _scanner.ScanAllAsync();

        Assert.Equal(0, r.Added);
        Assert.Equal(0, r.Removed);
        var after = _tracks.GetAll().OrderBy(t => t.RelPath).ToList();
        Assert.Equal(before.Select(t => t.Id), after.Select(t => t.Id)); // same songs: playlists etc. keep working
        Assert.All(after, t => Assert.StartsWith(PathUtil.Normalize(Path.Combine(newDisk, "Music")), t.Path));
        Assert.Equal(PathUtil.Normalize(Path.Combine(newDisk, "Music")), _roots.GetAll().Single().Path);
        var m = Assert.Single(moved!);
        Assert.Equal(root.Id, m.RootId);
    }

    [Fact]
    public async Task An_unplugged_disk_is_left_alone()
    {
        var disk = MakeDisk("DiskD");
        _locator.Mount = disk;
        _roots.Add(Path.Combine(disk, "Music"));
        await _scanner.ScanAllAsync();

        _locator.Mount = null;
        Assert.Empty(_roots.Relocate());
        Assert.Equal(2, _tracks.GetAll().Count);
    }

    [Fact]
    public void Older_folders_get_their_disk_remembered_when_it_is_connected()
    {
        var disk = MakeDisk("DiskD");
        Volumes.Locator = null; // added before disks were remembered
        _roots.Add(Path.Combine(disk, "Music"));
        Assert.Equal("", _roots.GetAll().Single().VolumeId);

        Volumes.Locator = _locator;
        _locator.Mount = disk;
        Assert.Empty(_roots.Relocate());
        Assert.Equal("vol1", _roots.GetAll().Single().VolumeId);
    }
}
