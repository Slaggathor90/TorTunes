using TorTunes.Sync;

namespace TorTunes.Sync.Tests;

/// <summary>The Mac disk list with pretend disks, so it runs on any system.</summary>
public class MacVolumeCatalogTests
{
    private static MacVolumeCatalog Make(params (string Mount, string Uuid, string Label, bool Removable)[] disks) =>
        new(() => disks.Select(d => d.Mount).ToList(),
            m => disks.Where(d => d.Mount == m).Select(d => new MacDiskInfo(d.Uuid, d.Label, d.Removable, "exFAT")).FirstOrDefault(),
            _ => (1000, 400));

    [Fact]
    public void Cards_come_first_with_a_mac_id()
    {
        var list = Make(("/", "AAAA", "Macintosh HD", false), ("/Volumes/CARD", "BBBB", "CARD", true)).List();
        Assert.Equal(["/Volumes/CARD", "/"], list.Select(v => v.RootPath));
        Assert.Equal("mac-uuid:BBBB", list[0].Id);
        Assert.True(list[0].Removable);
        Assert.Equal(400, list[0].FreeBytes);
    }

    [Fact]
    public void A_folder_on_a_card_belongs_to_the_card()
    {
        var c = Make(("/", "AAAA", "HD", false), ("/Volumes/CARD", "BBBB", "CARD", true));
        Assert.Equal("/Volumes/CARD", c.RootOf("/Volumes/CARD/Music"));
        Assert.Equal("/", c.RootOf("/Users/tor/Music"));
    }

    [Fact]
    public void An_unplugged_cards_folder_is_not_on_the_startup_disk()
    {
        var c = Make(("/", "AAAA", "HD", false));
        Assert.Null(c.RootOf("/Volumes/CARD/Music"));
        Assert.Null(c.RootOf("/Volumes/CARD2"));
    }

    [Fact]
    public void A_card_with_a_similar_name_is_not_mistaken_for_it()
    {
        var c = Make(("/", "AAAA", "HD", false), ("/Volumes/CARD", "BBBB", "CARD", true));
        Assert.Null(c.RootOf("/Volumes/CARD2/Music"));
    }

    [Fact]
    public void Reads_diskutils_plist()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict>
            <key>VolumeUUID</key><string>1234-ABCD</string><key>VolumeName</key><string>CARD</string>
            <key>FilesystemName</key><string>ExFAT</string><key>Internal</key><false/><key>Ejectable</key><true/>
            </dict></plist>
            """;
        var d = MacVolumeCatalog.ParseInfo(plist)!;
        Assert.Equal(("1234-ABCD", "CARD", true, "ExFAT"), (d.Uuid, d.Label, d.Removable, d.Format));
        Assert.Null(MacVolumeCatalog.ParseInfo("<plist><dict><key>VolumeName</key><string>x</string></dict></plist>"));
    }
}
