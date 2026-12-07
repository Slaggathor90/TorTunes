namespace TorTunes.MacHost.Tests;

public class AppleDoubleTests
{
    [Fact]
    public void Only_sidecars_next_to_a_real_file_are_removed()
    {
        var dir = Directory.CreateTempSubdirectory("tt-ad").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.flac"), "x");
            File.WriteAllText(Path.Combine(dir, "._a.flac"), "junk");
            File.WriteAllText(Path.Combine(dir, "._lonely.txt"), "keep");
            Assert.Equal(1, SyncMethods.RemoveAppleDouble(dir));
            Assert.True(File.Exists(Path.Combine(dir, "a.flac")));
            Assert.False(File.Exists(Path.Combine(dir, "._a.flac")));
            Assert.True(File.Exists(Path.Combine(dir, "._lonely.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
