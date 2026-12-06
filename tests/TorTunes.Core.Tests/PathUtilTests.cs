namespace TorTunes.Core.Tests;

public class PathUtilTests
{
    [Fact]
    public void Normalize_trims_and_makes_absolute()
    {
        Assert.Equal(TestPaths.Win(@"C:\Music\Rock"), PathUtil.Normalize(TestPaths.Win(@"C:\Music\Rock\")));
        Assert.Equal(TestPaths.Win(@"C:\Music\Rock"), PathUtil.Normalize(TestPaths.Win("C:/Music/./Rock//")));
        Assert.Equal(OperatingSystem.IsWindows() ? @"C:\" : "/", PathUtil.Normalize(OperatingSystem.IsWindows() ? @"C:\" : "/"));
    }

    [Fact]
    public void Key_ignores_case()
    {
        Assert.Equal(PathUtil.Key(@"c:\music\A.flac"), PathUtil.Key(@"C:\Music\a.FLAC"));
    }

    [Theory]
    [InlineData(@"C:\m\song.flac", true)]
    [InlineData(@"C:\m\song.FLAC", true)]
    [InlineData(@"C:\m\._song.flac", false)]
    [InlineData(@"C:\m\.song.flac.tortunes-abc.tmp.flac", false)]
    [InlineData(@"C:\m\cover.jpg", false)]
    [InlineData(@"D:\Music\.Trashes\501\song.flac", false)]
    [InlineData(@"D:\.Spotlight-V100\Store\song.mp3", false)]
    [InlineData(@"D:\$RECYCLE.BIN\S-1-5\song.flac", false)]
    [InlineData(@"D:\Music\.hidden band\song.flac", true)]
    public void Supported_files(string path, bool expected) =>
        Assert.Equal(expected, Audio.TagReader.IsSupported(TestPaths.Win(path)));

    [Theory]
    [InlineData(@"C:\Music\Rock", @"C:\Music", true)]
    [InlineData(@"C:\Music", @"C:\Music", true)]
    [InlineData(@"C:\Musical", @"C:\Music", false)]
    [InlineData(@"C:\Music", @"C:\Music\Rock", false)]
    [InlineData(@"D:\x", @"D:\", true)]
    public void IsSameOrInside(string child, string parent, bool expected) =>
        Assert.Equal(expected, PathUtil.IsSameOrInside(TestPaths.Win(child), TestPaths.Win(parent)));

    [Fact]
    public void Accented_letters_give_the_same_key_however_they_are_stored()
    {
        var composed = TestPaths.Win("D:\\Music\\Sigur R\u00F3s\\\u00C5g\u00E6tis byrjun\\01.flac");       // ó and Å as one character each
        var decomposed = TestPaths.Win("D:\\Music\\Sigur Ro\u0301s\\A\u030Ag\u00E6tis byrjun\\01.flac");   // letter + accent (as a Mac may write it)
        Assert.NotEqual(composed, decomposed);
        Assert.Equal(PathUtil.Key(composed), PathUtil.Key(decomposed));
        Assert.True(PathUtil.RelComparer.Equals("Sigur R\u00F3s/01.flac", "sigur ro\u0301s/01.FLAC"));
        Assert.True(PathUtil.IsSameOrInside(decomposed, TestPaths.Win("D:\\Music\\Sigur R\u00F3s")));
    }
}
