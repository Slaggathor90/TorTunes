using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class PageRulesTests
{
    private static Track Song(long id, string artist, string album, string title, string genre = "Rock", int year = 2000, int trackNo = 1) =>
        new() { Id = id, Artist = artist, AlbumArtist = artist, Album = album, Title = title, Genre = genre, Year = year, TrackNo = trackNo };

    private static readonly List<Track> Library =
    [
        Song(1, "Beta", "Two", "Zebra", "Jazz", 2005),
        Song(2, "Alpha", "One", "Apple", "", 1999),
        Song(3, "Alpha", "One", "Mango", "Rock", 1999, trackNo: 2),
    ];

    [Fact]
    public void Matching_albums_keeps_all_without_a_search_and_filters_with_one()
    {
        var albums = Grouping.Albums(Library);
        Assert.Equal(albums.Count, PageRules.MatchingAlbums(albums, "  ").Count);
        var hit = PageRules.MatchingAlbums(albums, "zebra");
        Assert.Single(hit);
        Assert.Equal("Two", hit[0].Title);
    }

    [Fact]
    public void Genres_reverse_but_No_genre_stays_last()
    {
        var up = PageRules.GenresFor(Library, null, false).Select(g => g.Name).ToList();
        var down = PageRules.GenresFor(Library, null, true).Select(g => g.Name).ToList();
        Assert.Equal(Grouping.NoGenre, up.Last());
        Assert.Equal(Grouping.NoGenre, down.Last());
        Assert.Equal(up.Where(n => n != Grouping.NoGenre).Reverse(), down.Where(n => n != Grouping.NoGenre));
    }

    [Fact]
    public void Genres_follow_the_search() =>
        Assert.Equal(["Jazz"], PageRules.GenresFor(Library, "zebra", false).Select(g => g.Name));

    [Theory]
    [InlineData("Title", false, "Apple,Mango,Zebra")]
    [InlineData("Title", true, "Zebra,Mango,Apple")]
    [InlineData("Year", false, "Apple,Mango,Zebra")]
    [InlineData(null, false, "Apple,Mango,Zebra")]
    public void Songs_sort_by_column(string? column, bool desc, string expected) =>
        Assert.Equal(expected, string.Join(",", PageRules.SortSongs(Library, column, desc, _ => false).Select(t => t.Title)));

    [Fact]
    public void Favorites_sort_first()
    {
        var order = PageRules.SortSongs(Library, "Favorite", false, t => t.Id == 1).Select(t => t.Id);
        Assert.Equal(1, order.First());
    }

    [Fact]
    public void Shuffle_keeps_every_song_and_is_repeatable_with_a_seed()
    {
        var a = PageRules.Shuffled(Library, new Random(7)).Select(t => t.Id).ToList();
        var b = PageRules.Shuffled(Library, new Random(7)).Select(t => t.Id).ToList();
        Assert.Equal(a, b);
        Assert.Equal([1L, 2L, 3L], a.Order());
    }

    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(1, 0, "Synced 1 device.")]
    [InlineData(2, 1, "Synced 2 devices, 1 already up to date.")]
    [InlineData(0, 3, "3 already up to date.")]
    public void Sync_all_summary(int synced, int upToDate, string expected) =>
        Assert.Equal(expected, SyncOperations.Summary(synced, upToDate));

    [Theory]
    [InlineData(true, 0, "Import stopped")]
    [InlineData(false, 2, "Import finished with errors")]
    [InlineData(false, 0, "Import complete")]
    public void Import_finish_title(bool cancelled, int failed, string expected) =>
        Assert.Equal(expected, ImportOperations.Title(cancelled, failed));
}
