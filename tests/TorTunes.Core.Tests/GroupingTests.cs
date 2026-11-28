using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

public class GroupingTests
{
    private static Track T(string title, string artist, string album, string albumArtist = "", int track = 0, int disc = 0, int year = 0) => new()
    {
        Title = title, Artist = artist, Album = album, AlbumArtist = albumArtist, TrackNo = track, DiscNo = disc, Year = year,
        Path = $@"C:\m\{artist}\{album}\{track:00} {title}.flac",
    };

    [Fact]
    public void Compilation_with_album_artist_stays_one_album()
    {
        var tracks = new[]
        {
            T("a", "Artist 1", "Hits", "Various Artists", 1),
            T("b", "Artist 2", "Hits", "Various Artists", 2),
        };
        var albums = Grouping.Albums(tracks);
        var album = Assert.Single(albums);
        Assert.Equal("Various Artists", album.Artist);
        Assert.True(album.HasVariousArtists);
    }

    [Fact]
    public void Same_album_title_by_different_artists_are_separate()
    {
        var albums = Grouping.Albums([T("a", "X", "Greatest Hits"), T("b", "Y", "Greatest Hits")]);
        Assert.Equal(2, albums.Count);
    }

    [Fact]
    public void Album_key_ignores_case()
    {
        var albums = Grouping.Albums([T("a", "Aurora", "Snow", track: 1), T("b", "aurora", "SNOW", track: 2)]);
        Assert.Single(albums);
    }

    [Fact]
    public void Tracks_sort_by_disc_then_number()
    {
        var album = Grouping.Albums([
            T("d2t1", "A", "X", track: 1, disc: 2), T("d1t2", "A", "X", track: 2, disc: 1),
            T("d1t1", "A", "X", track: 1, disc: 1), T("none", "A", "X"),
        ]).Single();
        Assert.Equal(["d1t1", "d1t2", "none", "d2t1"], album.Tracks.Select(t => t.Title));
        Assert.True(album.IsMultiDisc);
    }

    [Fact]
    public void Missing_tags_get_unknown_buckets_and_the_is_ignored_when_sorting()
    {
        var albums = Grouping.Albums([T("x", "", ""), T("y", "The Zebras", "Z"), T("z", "Abba", "A")]);
        Assert.Contains(albums, a => a.Artist == Grouping.UnknownArtist && a.Title == Grouping.UnknownAlbum);
        var artists = Grouping.Artists(albums).Select(a => a.Name).ToList();
        Assert.Equal(["Abba", Grouping.UnknownArtist, "The Zebras"], artists);
    }

    [Fact]
    public void Artist_albums_are_in_year_order()
    {
        var albums = Grouping.Albums([T("a", "A", "Later", year: 2020), T("b", "A", "Earlier", year: 2010)]);
        var artist = Grouping.Artists(albums).Single();
        Assert.Equal(["Earlier", "Later"], artist.Albums.Select(a => a.Title));
    }
}
