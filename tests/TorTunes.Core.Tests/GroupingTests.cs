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

    private static Track G(string genre, string album, int track)
    {
        var t = T($"t{track}", "A", album, track: track);
        t.Genre = genre;
        return t;
    }

    [Fact]
    public void Genres_ignore_case_and_use_the_most_common_spelling_with_no_genre_last()
    {
        var genres = Grouping.Genres([G("Rock", "X", 1), G("rock ", "X", 2), G("Rock", "Y", 1), G("", "Z", 1), G("Ambient", "Z", 2)]);
        Assert.Equal(["Ambient", "Rock", Grouping.NoGenre], genres.Select(g => g.Name));
        var rock = genres[1];
        Assert.Equal(2, rock.Albums.Count);
        Assert.Equal(3, rock.TrackCount);
    }

    [Fact]
    public void Recently_added_is_newest_first_in_sections_and_capped()
    {
        var now = new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Local);
        Track Added(string album, DateTime local) => new() { Title = "t", Artist = "A", Album = album, Path = $@"C:\m\{album}.flac", AddedTicks = local.ToUniversalTime().Ticks };
        var albums = Grouping.Albums(
        [
            Added("Old", new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local)),
            Added("Today", now.AddHours(-2)),
            Added("Yesterday", now.AddDays(-1)),
            Added("Week", now.AddDays(-4)),
            Added("Month", now.AddDays(-20)),
            Clear(Added("Never", now)),
        ]);

        var sections = Grouping.RecentlyAdded(albums, now, max: 10);
        var expectedOld = new DateTime(2026, 9, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal(["Today", "Yesterday", "This Week", "This Month", expectedOld], sections.Select(s => s.Title));
        Assert.Equal("Today", sections[0].Albums.Single().Title);

        Assert.Equal(2, Grouping.RecentlyAdded(albums, now, max: 2).Sum(s => s.Albums.Count));
    }

    private static Track Clear(Track t)
    {
        t.AddedTicks = 0; // unknown date: left out
        return t;
    }

    [Fact]
    public void Genre_names_are_one_spelling_each_sorted_without_blanks()
    {
        var names = Grouping.GenreNames([G("post-rock", "X", 1), G("Post-Rock", "X", 2), G("Post-Rock", "X", 3), G("", "Y", 1), G("Ambient", "Y", 2)]);
        Assert.Equal(["Ambient", "Post-Rock"], names);
    }

    [Fact]
    public void By_year_sorts_each_artists_albums_and_keeps_artist_order()
    {
        var albums = Grouping.Albums(
        [
            T("a", "Björk", "Debut", year: 1993), T("b", "Björk", "Vespertine", year: 2001), T("c", "Björk", "Demos"),
            T("d", "Aurora", "Infections", year: 2018), T("e", "Aurora", "All My Demons", year: 2016),
        ]);
        string Titles(IEnumerable<Album> list) => string.Join(",", list.Select(a => a.Title));
        Assert.Equal("All My Demons,Infections,Debut,Vespertine,Demos", Titles(Grouping.ByYear(albums, newestFirst: false)));
        Assert.Equal("Infections,All My Demons,Vespertine,Debut,Demos", Titles(Grouping.ByYear(albums, newestFirst: true)));
        // Artists Z to A stay Z to A.
        albums.Reverse();
        Assert.Equal("Vespertine,Debut,Demos,Infections,All My Demons", Titles(Grouping.ByYear(albums, newestFirst: true)));
    }
}
