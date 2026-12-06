using TorTunes.Core.Models;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class PlaylistRulesTests
{
    private static Track T(long id) => new() { Id = id, Title = "Song " + id };

    [Fact]
    public void Songs_already_in_the_playlist_are_split_off_in_order()
    {
        var (fresh, dupes) = PlaylistRules.SplitDuplicates([2, 4], [T(1), T(2), T(3), T(4), T(5)]);
        Assert.Equal([1L, 3, 5], fresh.Select(t => t.Id));
        Assert.Equal([2L, 4], dupes.Select(t => t.Id));
    }

    [Fact]
    public void An_empty_playlist_has_no_duplicates()
    {
        var (fresh, dupes) = PlaylistRules.SplitDuplicates([], [T(1), T(2)]);
        Assert.Equal(2, fresh.Count);
        Assert.Empty(dupes);
    }

    [Theory]
    [InlineData(1, 1, "Already in this playlist", "\"Mix\" already has 1 of these songs. Add it again, or skip it?")]
    [InlineData(5, 5, "All of these songs are already in this playlist", "\"Mix\" already has these songs. Add them again, or skip them?")]
    [InlineData(5, 1, "1 of 5 songs are already in this playlist", "\"Mix\" already has 1 of these songs. Add it again, or skip it?")]
    [InlineData(12, 3, "3 of 12 songs are already in this playlist", "\"Mix\" already has 3 of these songs. Add them again, or skip them?")]
    public void The_duplicate_question_reads_right(int total, int dupes, string title, string message)
    {
        var (t, m) = PlaylistRules.DuplicatePrompt("Mix", total, dupes);
        Assert.Equal(title, t);
        Assert.Equal(message, m);
    }

    [Fact]
    public void The_added_notice_covers_none_one_and_many()
    {
        Assert.Equal("No new songs added to \"Mix\".", PlaylistRules.AddedNotice("Mix", 0));
        Assert.Equal("Added 1 song to \"Mix\".", PlaylistRules.AddedNotice("Mix", 1));
        Assert.Equal("Added 7 songs to \"Mix\".", PlaylistRules.AddedNotice("Mix", 7));
    }
}
