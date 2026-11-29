using TorTunes.Core.Tags;

namespace TorTunes.Core.Tests;

public class TagChangesMergeTests
{
    [Fact]
    public void Fields_set_on_top_win_and_the_rest_are_kept()
    {
        var lookup = new TagChanges { Title = "Last Known Surroundings", Album = "Take Care", Year = 2011, MusicBrainzReleaseId = "abc" };
        var manual = new TagChanges { Album = "Take Care, Take Care, Take Care", Genre = "Post-Rock" };

        var c = lookup.MergedWith(manual);

        Assert.Equal("Last Known Surroundings", c.Title);
        Assert.Equal("Take Care, Take Care, Take Care", c.Album);
        Assert.Equal(2011, c.Year);
        Assert.Equal("Post-Rock", c.Genre);
        Assert.Equal("abc", c.MusicBrainzReleaseId);
        Assert.Equal("Take Care", lookup.Album); // the original isn't changed
    }

    [Fact]
    public void Cover_on_top_replaces_a_removal_and_a_removal_drops_a_cover()
    {
        var art = new byte[] { 1, 2, 3 };
        Assert.Same(art, new TagChanges { RemoveCover = true }.MergedWith(new TagChanges { Cover = art }).Cover);
        Assert.False(new TagChanges { RemoveCover = true }.MergedWith(new TagChanges { Cover = art }).RemoveCover);

        var removed = new TagChanges { Cover = art }.MergedWith(new TagChanges { RemoveCover = true });
        Assert.Null(removed.Cover);
        Assert.True(removed.RemoveCover);
    }

    [Fact]
    public void Merging_nothing_on_top_changes_nothing()
    {
        var c = new TagChanges { Artist = "Explosions in the Sky" }.MergedWith(new TagChanges());
        Assert.Equal("Explosions in the Sky", c.Artist);
        Assert.True(new TagChanges().MergedWith(new TagChanges()).IsEmpty);
    }
}
