using TorTunes.Core.Library;

namespace TorTunes.Core.Tests;

/// <summary>The Mac locator's logic with pretend disks, so it runs on any system. (Real diskutil: see the real-disk test.)</summary>
public class MacVolumeLocatorTests
{
    private static MacVolumeLocator Make(params (string Mount, string? Uuid)[] disks) =>
        new(() => disks.Select(d => d.Mount).ToList(), m => disks.First(d => d.Mount == m).Uuid);

    [Fact]
    public void A_folder_belongs_to_the_deepest_disk_holding_it()
    {
        var locator = Make(("/", "AAAA"), ("/Volumes/Music", "BBBB"));
        Assert.Equal("mac-uuid:BBBB", locator.IdOf("/Volumes/Music/Albums/Artist"));
        Assert.Equal("mac-uuid:AAAA", locator.IdOf("/Users/tor/Music"));
    }

    [Fact]
    public void A_disk_with_a_similar_name_is_not_mistaken_for_it()
    {
        var locator = Make(("/", "AAAA"), ("/Volumes/Music", "BBBB"));
        Assert.Equal("mac-uuid:AAAA", locator.IdOf("/Volumes/Music2/Albums"));
    }

    [Fact]
    public void The_disk_is_found_again_under_a_new_name()
    {
        var before = Make(("/", "AAAA"), ("/Volumes/Music", "BBBB"));
        var id = before.IdOf("/Volumes/Music/Albums")!;
        var after = Make(("/", "AAAA"), ("/Volumes/Music 1", "BBBB"));
        Assert.Equal("/Volumes/Music 1", after.RootOf(id));
    }

    [Fact]
    public void A_disk_that_is_not_connected_has_no_root()
    {
        Assert.Null(Make(("/", "AAAA")).RootOf("mac-uuid:BBBB"));
    }

    [Fact]
    public void Ids_from_another_system_are_not_ours()
    {
        Assert.Null(Make(("/", "AAAA")).RootOf("win-serial:1234ABCD"));
    }

    [Fact]
    public void A_disk_without_a_uuid_gives_no_id()
    {
        Assert.Null(Make(("/Volumes/Odd", null)).IdOf("/Volumes/Odd/x"));
    }

    [Fact]
    public void The_uuid_is_read_from_the_diskutil_plist()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
              <key>VolumeName</key><string>Music</string>
              <key>VolumeUUID</key><string>B7E40801-FB8E-481C-AE75-11D340AC8E6F</string>
            </dict></plist>
            """;
        Assert.Equal("B7E40801-FB8E-481C-AE75-11D340AC8E6F", MacVolumeLocator.ParseVolumeUuid(plist));
        Assert.Null(MacVolumeLocator.ParseVolumeUuid("<plist><dict><key>VolumeName</key><string>x</string></dict></plist>"));
        Assert.Null(MacVolumeLocator.ParseVolumeUuid("not xml"));
    }

    [Fact]
    public void Real_diskutil_knows_the_startup_disk()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var id = new MacVolumeLocator().IdOf(Path.GetTempPath());
        Assert.NotNull(id);
        Assert.NotNull(new MacVolumeLocator().RootOf(id));
    }
}
