namespace TorTunes.Core.Tests;

public class PathUtilTests
{
    [Fact]
    public void Normalize_trims_and_makes_absolute()
    {
        Assert.Equal(@"C:\Music\Rock", PathUtil.Normalize(@"C:\Music\Rock\"));
        Assert.Equal(@"C:\Music\Rock", PathUtil.Normalize(@"C:/Music/./Rock//"));
        Assert.Equal(@"C:\", PathUtil.Normalize(@"C:\"));
    }

    [Fact]
    public void Key_ignores_case()
    {
        Assert.Equal(PathUtil.Key(@"c:\music\A.flac"), PathUtil.Key(@"C:\Music\a.FLAC"));
    }

    [Theory]
    [InlineData(@"C:\Music\Rock", @"C:\Music", true)]
    [InlineData(@"C:\Music", @"C:\Music", true)]
    [InlineData(@"C:\Musical", @"C:\Music", false)]
    [InlineData(@"C:\Music", @"C:\Music\Rock", false)]
    [InlineData(@"D:\x", @"D:\", true)]
    public void IsSameOrInside(string child, string parent, bool expected) =>
        Assert.Equal(expected, PathUtil.IsSameOrInside(child, parent));
}
