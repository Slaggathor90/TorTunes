using TorTunes.Core.Models;

namespace TorTunes.Sync.Tests;

public class PathNamingTests
{
    private static Track T(string title = "Song", string artist = "Artist", string album = "Album", int year = 2020, int track = 3, int disc = 1, string albumArtist = "") =>
        new() { Title = title, Artist = artist, Album = album, Year = year, TrackNo = track, DiscNo = disc, AlbumArtist = albumArtist, Path = @"C:\m\x.flac" };

    [Fact]
    public void Default_pattern() =>
        Assert.Equal("Artist/Album (2020)/03 - Song.flac", PathNaming.Build(PathNaming.DefaultPattern, T(), ".flac", multiDisc: false));

    [Fact]
    public void Multi_disc_albums_get_a_disc_prefix() =>
        Assert.Equal("Artist/Album (2020)/2-03 - Song.flac", PathNaming.Build(PathNaming.DefaultPattern, T(disc: 2), ".flac", multiDisc: true));

    [Fact]
    public void Missing_year_and_track_leave_no_empty_brackets_or_dashes() =>
        Assert.Equal("Artist/Album/Song.mp3", PathNaming.Build(PathNaming.DefaultPattern, T(year: 0, track: 0), ".mp3", false));

    [Fact]
    public void Album_artist_is_used_with_artist_fallback()
    {
        Assert.StartsWith("Various/", PathNaming.Build(PathNaming.DefaultPattern, T(albumArtist: "Various"), ".flac", false));
        Assert.StartsWith("Unknown Artist/Unknown Album (2020)/", PathNaming.Build(PathNaming.DefaultPattern, T(artist: "", album: ""), ".flac", false));
    }

    [Fact]
    public void Characters_fat_rejects_are_replaced()
    {
        var p = PathNaming.Build(PathNaming.DefaultPattern, T(title: "What? <Live>: \"Part 1/2\" *|", artist: "AC/DC", album: "Back. "), ".flac", false);
        Assert.Equal("AC_DC/Back. (2020)/03 - What_ _Live__ _Part 1_2_ __.flac", p);
        foreach (var segment in p.Split('/'))
        {
            Assert.DoesNotContain(segment, c => "\"*:<>?\\|".Contains(c));
            Assert.False(segment.EndsWith('.') || segment.EndsWith(' '));
        }
    }

    [Fact]
    public void Trailing_dots_and_reserved_names_are_fixed()
    {
        Assert.Equal("Artist/Album/03 - Song.flac", PathNaming.Build("{Artist}/{Album}/{Track:00} - {Title}.{ext}", T(album: "Album..."), ".flac", false));
        Assert.Equal("_CON/Album/03 - Song.flac", PathNaming.Build("{Artist}/{Album}/{Track:00} - {Title}.{ext}", T(artist: "CON"), ".flac", false));
    }

    [Fact]
    public void Very_long_names_are_shortened_but_keep_the_extension()
    {
        var p = PathNaming.Build(PathNaming.DefaultPattern, T(title: new string('x', 400)), ".flac", false);
        var file = p.Split('/')[^1];
        Assert.True(file.Length <= 120);
        Assert.EndsWith(".flac", file);
    }

    [Fact]
    public void Unicode_is_kept()
    {
        Assert.Equal("Sigur Rós/Ágætis byrjun (1999)/01 - Svefn-g-englar.flac",
            PathNaming.Build(PathNaming.DefaultPattern, T("Svefn-g-englar", "Sigur Rós", "Ágætis byrjun", 1999, 1), ".flac", false));
    }
}
