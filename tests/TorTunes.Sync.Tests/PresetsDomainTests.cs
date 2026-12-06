using TorTunes.Core;
using TorTunes.Core.Tests;
using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>Sync presets follow the library disk, but never the drive they sync to.</summary>
public class PresetsDomainTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;

    public PresetsDomainTests()
    {
        _lib = _dir.Sub("Disk", "Music");
        for (int i = 1; i <= 3; i++)
            TestAudio.Make(Path.Combine(_lib, $"0{i}.flac"), "flac", freq: 300 + i * 100, title: $"Song {i}", artist: "Band", album: "First", track: i);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class Machine(LibraryDb db, IReadOnlyList<Core.Models.LibraryRoot> roots, string name)
    {
        public LibraryDb Db => db;
        public SyncStore Store { get; } = new(db);
        public TrackRepository Tracks { get; } = new(db);
        public PlaylistRepository Playlists { get; } = new(db);

        public void Sync()
        {
            var folder = HomeFile.FolderOf(roots[0].Path);
            HomeSync.Sync(folder, name, new IdMapDomain(db, roots));
            HomeSync.Sync(folder, name, new PlaylistsDomain(db));
            HomeSync.Sync(folder, name, new PresetsDomain(Store));
        }

        public string KeyOf(int n) => PathUtil.Key(Tracks.GetAll().Single(t => t.RelPath.EndsWith($"0{n}.flac")).Path);
    }

    private async Task<Machine> Connect(string name)
    {
        var db = new LibraryDb(_dir.Sub(name, "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        IdMapDomain.LoadHints(db, roots);
        await new LibraryScanner(db).ScanAllAsync();
        return new Machine(db, roots, name);
    }

    [Fact]
    public async Task A_preset_arrives_with_its_songs_and_playlists_but_without_the_drive()
    {
        var pc = await Connect("pc");
        var list = pc.Playlists.Create("Run", pc.Tracks.GetAll().Select(t => t.Id));
        var preset = new Preset
        {
            Name = "Car", TargetSubfolder = "Tunes", ExportPlaylists = false,
            Destination = new Destination { Kind = DestinationKind.Volume, VolumeSerial = 0xABCD1234, VolumeLabel = "SD" },
            Selection = new Selection { Artists = ["Band"], Tracks = [pc.KeyOf(2)], Playlists = [list.Id], ExcludedTracks = [pc.KeyOf(3)] },
        };
        pc.Store.SavePreset(preset);
        pc.Sync();

        var mac = await Connect("mac");
        mac.Sync();
        var got = Assert.Single(mac.Store.GetPresets());
        Assert.Equal(("Car", "Tunes", false), (got.Name, got.TargetSubfolder, got.ExportPlaylists));
        Assert.Equal(["Band"], got.Selection.Artists);
        Assert.Equal([mac.KeyOf(2)], got.Selection.Tracks);
        Assert.Equal([mac.KeyOf(3)], got.Selection.ExcludedTracks);
        Assert.Equal([mac.Playlists.GetAll().Single().Id], got.Selection.Playlists);
        Assert.Equal((0u, ""), (got.Destination.VolumeSerial, got.Destination.VolumeId));       // the PC's card is not the Mac's
        Assert.Equal(DestinationKind.Folder, got.Destination.Kind);
    }

    [Fact]
    public async Task Each_computer_keeps_its_own_destination_when_the_preset_changes_elsewhere()
    {
        var pc = await Connect("pc");
        pc.Store.SavePreset(new Preset { Name = "Car", Destination = new Destination { FolderPath = _dir.Sub("pc-card") } });
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();
        var onMac = mac.Store.GetPresets().Single();
        onMac.Destination = new Destination { FolderPath = _dir.Sub("mac-card") };
        mac.Store.SavePreset(onMac);               // only the destination changed: nothing to send
        mac.Sync();

        await Task.Delay(20);
        var p = pc.Store.GetPresets().Single();
        p.Name = "Car 2";
        pc.Store.SavePreset(p);
        pc.Sync(); mac.Sync();

        var after = mac.Store.GetPresets().Single();
        Assert.Equal("Car 2", after.Name);
        Assert.Equal(_dir.Sub("mac-card"), after.Destination.FolderPath);
        Assert.Equal(_dir.Sub("pc-card"), pc.Store.GetPresets().Single().Destination.FolderPath);
    }

    [Fact]
    public async Task A_deleted_preset_stays_deleted_and_the_old_one_is_not_resurrected()
    {
        var pc = await Connect("pc");
        pc.Store.SavePreset(new Preset { Name = "Old" });
        pc.Sync();
        var mac = await Connect("mac");
        mac.Sync();
        await Task.Delay(20);
        mac.Store.DeletePreset(mac.Store.GetPresets().Single().Id);
        mac.Sync(); pc.Sync(); mac.Sync();
        Assert.Empty(pc.Store.GetPresets());
        Assert.Empty(mac.Store.GetPresets());
    }

    [Fact]
    public async Task Songs_not_scanned_yet_are_kept_aside_and_come_in_later()
    {
        var pc = await Connect("pc");
        pc.Store.SavePreset(new Preset { Name = "Few", Selection = new Selection { Tracks = [pc.KeyOf(1), pc.KeyOf(2), pc.KeyOf(3)] } });
        pc.Sync();

        var db = new LibraryDb(_dir.Sub("late", "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        IdMapDomain.LoadHints(db, roots);
        var scanner = new LibraryScanner(db);
        var late = new Machine(db, roots, "late");
        scanner.RefreshFiles([Path.Combine(_lib, "01.flac")]);
        late.Sync();
        Assert.Single(late.Store.GetPresets().Single().Selection.Tracks);

        await scanner.ScanAllAsync();
        late.Sync();
        Assert.Equal(3, late.Store.GetPresets().Single().Selection.Tracks.Count);
        pc.Sync();
        Assert.Equal(3, pc.Store.GetPresets().Single().Selection.Tracks.Count); // the short list never overwrote the disk
    }
}
