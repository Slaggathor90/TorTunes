using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class FormatAndFilterTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
    public void Bytes_are_shown_in_the_right_unit(long bytes, string expected)
    {
        // Sizes follow the computer's number format (a Norwegian Mac shows "1,5 KB"); the expectations are written with dots.
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { Assert.Equal(expected, Format.Bytes(bytes)); }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }

    [Theory]
    [InlineData(65_000, "1:05")]
    [InlineData(3_661_000, "1:01:01")]
    public void Times_drop_the_hours_when_under_an_hour(long ms, string expected) =>
        Assert.Equal(expected, Format.Time(ms));

    [Fact]
    public void Track_numbers_of_zero_show_as_blank()
    {
        Assert.Equal("", Format.Num(0));
        Assert.Equal("7", Format.Num(7));
    }

    [Fact]
    public void Every_word_of_the_search_must_match_somewhere()
    {
        var songs = new List<Track>
        {
            new() { Title = "Ghost", Artist = "Karnivool", Album = "In Verses", Genre = "Rock" },
            new() { Title = "Ghost", Artist = "Other", Album = "Elsewhere", Genre = "Pop" },
        };
        Assert.Equal(2, LibraryFilter.Apply(songs, "ghost").Count());
        Assert.Single(LibraryFilter.Apply(songs, "ghost karnivool"));
        Assert.Empty(LibraryFilter.Apply(songs, "ghost jazz"));
        Assert.Equal(2, LibraryFilter.Apply(songs, "   ").Count()); // blank search shows everything
    }
}
