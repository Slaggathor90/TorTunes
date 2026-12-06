using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class PlaySourceTests
{
    private static Track Song(string artist = "Karnivool", string album = "Sound Awake", string genre = "Rock", long id = 1) =>
        new() { Id = id, Artist = artist, AlbumArtist = artist, Album = album, Genre = genre, Title = "Song" };

    private static (string Tag, object? Parameter) Go(PlaySource? source, Track t, bool favorite = false, params long[] inPlaylist) =>
        PlaySources.Destination(source, t, _ => favorite, _ => inPlaylist);

    [Fact]
    public void Without_a_source_the_song_is_shown_in_its_album()
    {
        var t = Song();
        var (tag, parameter) = Go(null, t);
        Assert.Equal("albums", tag);
        Assert.Equal(Core.Library.Grouping.AlbumKey(t), parameter);
    }

    [Theory]
    [InlineData("recent")]
    [InlineData("played")]
    [InlineData("mostplayed")]
    public void History_pages_open_with_no_parameter(string tag)
    {
        var (t, p) = Go(new PlaySource(tag, null), Song());
        Assert.Equal(tag, t);
        Assert.Null(p);
    }

    [Fact]
    public void Songs_page_scrolls_to_the_song()
    {
        var (tag, p) = Go(new PlaySource("songs", null), Song(id: 42));
        Assert.Equal("songs", tag);
        Assert.Equal(42L, p);
    }

    [Fact]
    public void Favorites_only_if_the_song_is_still_a_favorite()
    {
        Assert.Equal("favorites", Go(new PlaySource("favorites", null), Song(), favorite: true).Tag);
        Assert.Equal("albums", Go(new PlaySource("favorites", null), Song(), favorite: false).Tag);
    }

    [Fact]
    public void Artist_and_genre_pages_need_the_song_to_still_belong()
    {
        var t = Song(artist: "Karnivool", genre: "Rock");
        Assert.Equal(("artists", (object?)"karnivool"), Go(new PlaySource("artists", "karnivool"), t));
        Assert.Equal("albums", Go(new PlaySource("artists", "Someone Else"), t).Tag);
        Assert.Equal(("genres", (object?)"Rock"), Go(new PlaySource("genres", "Rock"), t));
        Assert.Equal("albums", Go(new PlaySource("genres", "Jazz"), t).Tag);
    }

    [Fact]
    public void Playlist_pages_need_the_song_to_still_be_in_the_playlist()
    {
        var t = Song(id: 7);
        Assert.Equal(("playlist:5", (object?)5L), Go(new PlaySource("playlist:5", null), t, false, 3, 7));
        Assert.Equal("albums", Go(new PlaySource("playlist:5", null), t, false, 3).Tag);
        Assert.Equal("albums", Go(new PlaySource("playlist:oops", null), t, false, 7).Tag);
    }

    [Theory]
    [InlineData("albums", null, "Albums")]
    [InlineData("recent", null, "Recently Added")]
    [InlineData("played", null, "Recently Played")]
    [InlineData("mostplayed", null, "Most Played")]
    [InlineData("favorites", null, "Favorites")]
    [InlineData("songs", null, "Songs")]
    [InlineData("artists", "Karnivool", "Karnivool")]
    [InlineData("artists", null, "Artists")]
    [InlineData("genres", null, "Genres")]
    public void Labels_name_the_destination(string tag, string? parameter, string expected) =>
        Assert.Equal(expected, PlaySources.Label(tag, parameter, _ => null));

    [Fact]
    public void A_playlist_label_is_its_name_or_a_fallback()
    {
        Assert.Equal("Road trip", PlaySources.Label("playlist:5", 5L, id => id == 5 ? "Road trip" : null));
        Assert.Equal("a playlist", PlaySources.Label("playlist:9", 9L, _ => null));
    }
}
