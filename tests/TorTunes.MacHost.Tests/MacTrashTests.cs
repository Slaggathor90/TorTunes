using TorTunes.MacHost;

namespace TorTunes.MacHost.Tests;

public class MacTrashTests
{
    [Fact]
    public void A_file_goes_to_the_trash_and_can_be_found_there()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var dir = Path.Combine(Path.GetTempPath(), "tortunes-trash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var name = "tortunes-test-" + Guid.NewGuid().ToString("N") + ".txt";
        var file = Path.Combine(dir, name);
        File.WriteAllText(file, "test");
        var inTrash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash", name);
        try
        {
            Assert.Equal(1, new MacTrash().Send([file]));
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(inTrash), "the file should be in the Trash");
        }
        finally
        {
            if (File.Exists(inTrash)) File.Delete(inTrash); // clean up our own test file
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Only_folders_left_empty_are_removed_and_never_above_the_top()
    {
        var top = Path.Combine(Path.GetTempPath(), "tortunes-empty-" + Guid.NewGuid().ToString("N"));
        var album = Path.Combine(top, "Artist", "Album");
        var other = Path.Combine(top, "Other");
        Directory.CreateDirectory(album);
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "cover.jpg"), "x"); // something left in it
        try
        {
            new MacTrash().RemoveEmptyFolders([Path.Combine(album, "01.flac"), Path.Combine(other, "02.flac")], top, keepTop: true);
            Assert.False(Directory.Exists(Path.Combine(top, "Artist")));
            Assert.True(Directory.Exists(other));
            Assert.True(Directory.Exists(top));
        }
        finally { Directory.Delete(top, recursive: true); }
    }
}
