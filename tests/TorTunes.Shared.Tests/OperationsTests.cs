using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class OperationsTests
{
    private static Track Song(long id, string artist, string album, string title = "T") =>
        new() { Id = id, Artist = artist, AlbumArtist = artist, Album = album, Title = title };

    [Fact]
    public void Whole_album_means_every_library_song_of_it()
    {
        var lib = new List<Track> { Song(1, "A", "X"), Song(2, "A", "X"), Song(3, "A", "Y") };
        Assert.True(DeleteRules.IsWholeAlbum([lib[0], lib[1]], lib));
        Assert.False(DeleteRules.IsWholeAlbum([lib[0]], lib));
        Assert.True(DeleteRules.IsWholeAlbum([lib[2]], lib));
        Assert.False(DeleteRules.IsWholeAlbum([lib[0], lib[2]], lib));
        Assert.False(DeleteRules.IsWholeAlbum([], lib));
    }

    [Fact]
    public void Menu_text_follows_the_selection()
    {
        var lib = new List<Track> { Song(1, "A", "X"), Song(2, "A", "X"), Song(3, "A", "Y") };
        Assert.Equal("Delete Album…", DeleteRules.MenuText([lib[0], lib[1]], lib));
        Assert.Equal("Delete Song…", DeleteRules.MenuText([lib[2]], lib));
        Assert.Equal("Delete Album…", DeleteRules.MenuText([lib[2]], lib, fromAlbumMenu: true));
        Assert.Equal("Delete 2 Songs…", DeleteRules.MenuText([lib[0], lib[2]], lib));
    }

    [Fact]
    public void Wording_uses_the_systems_trash_name()
    {
        Assert.Equal("Also move the files to the Trash", DeleteRules.TickBoxText("Trash"));
        Assert.Contains("restored from the Recycle Bin", DeleteRules.Hint(true, "Recycle Bin"));
        Assert.Contains("keep the files on disk", DeleteRules.Hint(false, "Trash"));
        Assert.StartsWith("The 3 songs", DeleteRules.Message(3));
        Assert.StartsWith("The song ", DeleteRules.Message(1));
    }

    [Fact]
    public void Track_sets_cover_songs_albums_artists_and_unknowns()
    {
        var tracks = new List<Track> { Song(1, "A", "X"), Song(2, "A", "Y") };
        var albums = Core.Library.Grouping.Albums(tracks);
        var artists = Core.Library.Grouping.Artists(albums);
        Assert.Single(TrackSets.Of(tracks[0]));
        Assert.Single(TrackSets.Of(albums[0]));
        Assert.Equal(2, TrackSets.Of(artists[0]).Count);
        Assert.Equal(2, TrackSets.Of(new FavoriteArtistRow(artists[0], "ar_1")).Count);
        Assert.Empty(TrackSets.Of("nope"));
        Assert.Empty(TrackSets.Of(null));
    }

    [Fact]
    public void Featured_artists_move_to_the_title_and_unchanged_songs_are_skipped()
    {
        var feat = Song(1, "Main feat. Guest", "X", "Song");
        var plain = Song(2, "Main", "X", "Other");
        var edits = TagOperations.WithFeaturedMoved([feat, plain]);
        Assert.Single(edits);
        Assert.Equal(feat, edits[0].Track);
        Assert.Equal("Main", edits[0].Changes.Artist);
        Assert.Contains("Guest", edits[0].Changes.Title);
    }

    [Fact]
    public void Renamed_artist_is_the_most_common_new_group_name()
    {
        var tracks = new List<Track> { Song(1, "Old", "X"), Song(2, "Old", "Y") };
        Assert.Null(TagOperations.RenamedArtist(tracks, new TagChanges { Genre = "Rock" }));
        Assert.Equal("New", TagOperations.RenamedArtist(tracks, new TagChanges { Artist = "New", AlbumArtist = "New" }));
        Assert.Null(TagOperations.RenamedArtist([], new TagChanges { Artist = "New" }));
    }
}
