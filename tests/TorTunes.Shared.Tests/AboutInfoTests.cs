using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class AboutInfoTests
{
    [Fact]
    public void The_non_commercial_rule_is_stated_and_bass_is_listed()
    {
        Assert.Contains("not for sale", AboutInfo.Summary);
        Assert.Contains(AboutInfo.Components, c => c.Name.Contains("BASS") && c.Licence.Contains("non-commercial"));
    }

    [Fact]
    public void Every_entry_has_a_name_licence_and_link()
    {
        foreach (var c in AboutInfo.Components.Concat(AboutInfo.Services))
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            Assert.False(string.IsNullOrWhiteSpace(c.Licence));
            Assert.StartsWith("https://", c.Url);
        }
    }

    [Fact]
    public void Version_line_marks_development_builds()
    {
        Assert.Equal("TorTunes 1.2.3.4", AboutInfo.VersionLine(new Version(1, 2, 3, 4)));
        Assert.Equal("TorTunes 1.0.0 (development build)", AboutInfo.VersionLine(new Version(1, 0, 0, 0)));
    }

    [Fact]
    public void The_notices_file_exists_at_the_repo_root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "TorTunes.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        Assert.True(File.Exists(Path.Combine(dir!, AboutInfo.NoticesFile)));
    }
}
