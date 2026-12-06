using TorTunes.Core;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>Destinations are found by disk id on any system; a Mac supplies its own catalog (pretend ones here).</summary>
[Collection("VolumeCatalog")]
public class VolumeInfoTests : IDisposable
{
    private readonly IVolumeCatalog? _before = VolumeInfo.Catalog;

    public void Dispose() => VolumeInfo.Catalog = _before;

    // Pretend disks live under <temp>/vols/<name>; the pretend startup disk is everything else.
    private static readonly string Vols = PathUtil.Normalize(Path.Combine(Path.GetTempPath(), "vols"));
    private static string At(string rel) => PathUtil.Normalize(Path.Combine(Vols, rel));

    private sealed class Fake(params VolumeEntry[] disks) : IVolumeCatalog
    {
        public IReadOnlyList<VolumeEntry> List() => disks;

        // The deepest disk root that holds the path. Under "vols" with no such disk, the card is unplugged: null,
        // never the startup disk (that is the Mac trap).
        public string? RootOf(string path)
        {
            var full = PathUtil.Normalize(path);
            var hit = disks.Select(d => d.RootPath).Where(r => PathUtil.IsSameOrInside(full, r)).OrderByDescending(r => r.Length).FirstOrDefault();
            return hit ?? (PathUtil.IsSameOrInside(full, Vols) ? null : Path.GetPathRoot(full));
        }
    }

    private static VolumeEntry Card(string name, string id, string label = "SD", bool removable = true) =>
        new(At(name), label, id, removable, 1000, 500, "exFAT");

    [Fact]
    public void A_card_is_found_again_under_another_name_by_its_id()
    {
        var dest = new Destination { Kind = DestinationKind.Volume, VolumeId = "mac-uuid:ABC", VolumeRelativePath = "/Music" };
        VolumeInfo.Catalog = new Fake(Card("NO NAME", "mac-uuid:ABC"));
        Assert.Equal(At("NO NAME/Music"), VolumeInfo.Resolve(dest));
        VolumeInfo.Catalog = new Fake(Card("NO NAME 1", "mac-uuid:ABC"));
        Assert.Equal(At("NO NAME 1/Music"), VolumeInfo.Resolve(dest));
    }

    [Fact]
    public void Two_cards_with_the_same_name_are_told_apart_and_an_unplugged_one_is_not_connected()
    {
        var dest = new Destination { Kind = DestinationKind.Volume, VolumeId = "mac-uuid:B" };
        VolumeInfo.Catalog = new Fake(Card("NO NAME", "mac-uuid:A", "NO NAME"));
        Assert.Null(VolumeInfo.Resolve(dest));
    }

    [Fact]
    public void A_preset_from_before_VolumeId_is_found_by_its_windows_serial()
    {
        var dest = new Destination { Kind = DestinationKind.Volume, VolumeSerial = 0xABCD1234, VolumeRelativePath = "Tunes" };
        VolumeInfo.Catalog = new Fake(Card("E", "win-serial:ABCD1234"));
        Assert.Equal(At("E/Tunes"), VolumeInfo.Resolve(dest));
        Assert.Equal("win-serial:ABCD1234", VolumeInfo.IdOf(dest));
    }

    [Fact]
    public void Choosing_a_folder_on_a_card_stores_its_id_and_on_windows_also_the_serial()
    {
        VolumeInfo.Catalog = new Fake(Card("SD", "win-serial:ABCD1234", "Walkman"), Card("Backup", "mac-uuid:Z", "Backup", removable: false));
        var win = VolumeInfo.ForFolder(At("SD/Music"), preferVolume: true);
        Assert.Equal((DestinationKind.Volume, "win-serial:ABCD1234", 0xABCD1234u, "Walkman"), (win.Kind, win.VolumeId, win.VolumeSerial, win.VolumeLabel));
        Assert.Equal("Music", win.VolumeRelativePath.Trim((char)92, '/'));

        VolumeInfo.Catalog = new Fake(Card("SD", "mac-uuid:XYZ", "Walkman"));
        var mac = VolumeInfo.ForFolder(At("SD"), preferVolume: true);
        Assert.Equal(("mac-uuid:XYZ", 0u, ""), (mac.VolumeId, mac.VolumeSerial, mac.VolumeRelativePath));
        Assert.Equal("Walkman", mac.DisplayName);
    }

    [Fact]
    public void A_fixed_disk_or_no_wish_for_a_volume_stays_a_plain_folder()
    {
        VolumeInfo.Catalog = new Fake(Card("Backup", "mac-uuid:Z", "Backup", removable: false));
        Assert.Equal(DestinationKind.Folder, VolumeInfo.ForFolder(At("Backup/Music"), preferVolume: true).Kind);
        VolumeInfo.Catalog = new Fake(Card("SD", "mac-uuid:A"));
        Assert.Equal(DestinationKind.Folder, VolumeInfo.ForFolder(At("SD/Music"), preferVolume: false).Kind);
    }

    [Fact]
    public void A_folder_on_an_unplugged_card_is_not_connected_even_though_the_startup_disk_is()
    {
        VolumeInfo.Catalog = new Fake();
        var dest = new Destination { Kind = DestinationKind.Folder, FolderPath = At("SD/Music") };
        Assert.Null(VolumeInfo.Resolve(dest));
        VolumeInfo.Catalog = new Fake(Card("SD", "mac-uuid:A"));
        Assert.NotNull(VolumeInfo.Resolve(dest));
    }

    [Fact]
    public void A_destination_with_nothing_chosen_has_a_name_and_is_not_connected()
    {
        VolumeInfo.Catalog = new Fake(Card("SD", "mac-uuid:A"));
        var none = new Destination { Kind = DestinationKind.Volume };
        Assert.Null(VolumeInfo.Resolve(none));
        Assert.Equal("Removable disk", none.DisplayName);
        Assert.False(none.IsChosen);
        Assert.False(new Destination().IsChosen); // what a preset from the library disk starts with
        Assert.True(new Destination { Kind = DestinationKind.Folder, FolderPath = "X" }.IsChosen);
        Assert.True(new Destination { Kind = DestinationKind.Volume, VolumeId = "mac-uuid:A" }.IsChosen);
        Assert.True(new Destination { Kind = DestinationKind.Volume, VolumeSerial = 1 }.IsChosen);
    }

    [Fact]
    public void The_real_windows_catalog_lists_disks_by_serial_and_finds_the_disk_of_a_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var catalog = new WindowsVolumeCatalog();
        var disks = catalog.List();
        Assert.NotEmpty(disks);
        Assert.All(disks, d => Assert.NotNull(WindowsVolumeCatalog.SerialOf(d.Id)));
        var root = catalog.RootOf(Path.Combine(Path.GetTempPath(), "does", "not", "exist"));
        Assert.Contains(disks, d => PathUtil.Key(d.RootPath) == PathUtil.Key(root!));
        var dest = VolumeInfo.ForFolder(Path.GetTempPath(), preferVolume: false);
        Assert.NotNull(VolumeInfo.Resolve(dest));
    }
}