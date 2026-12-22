using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class RandomPickerTests
{
    private static string[] Items(int n) => Enumerable.Range(1, n).Select(i => "k" + i).ToArray();

    /// <summary>Always takes the first candidate, so tests are predictable.</summary>
    private static RandomPicker First() => new(_ => 0);

    [Fact]
    public void Empty_list_gives_nothing() => Assert.Null(First().Pick([], null));

    [Fact]
    public void One_item_is_shown_even_when_it_is_current()
    {
        var p = First();
        Assert.Equal("k1", p.Pick(["k1"], "k1"));
        Assert.Equal("k1", p.Pick(["k1"], "k1"));
    }

    [Fact]
    public void Two_items_always_switch_to_the_other()
    {
        var p = new RandomPicker();
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal("k2", p.Pick(["k1", "k2"], "k1"));
            Assert.Equal("k1", p.Pick(["k1", "k2"], "k2"));
        }
    }

    [Fact]
    public void Never_picks_the_current_item_when_there_is_a_choice()
    {
        var p = new RandomPicker();
        var items = Items(5);
        for (int i = 0; i < 200; i++) Assert.NotEqual("k3", p.Pick(items, "k3"));
    }

    [Fact]
    public void Recent_picks_are_skipped()
    {
        var items = Items(10); // memory cap is 5
        var p = First();
        var picked = new List<string>();
        for (int i = 0; i < 5; i++) picked.Add(p.Pick(items, null)!);
        Assert.Equal(5, picked.Distinct().Count()); // always the first one not yet used
        Assert.Equal(["k1", "k2", "k3", "k4", "k5"], picked);
        // The oldest is forgotten once more than 5 are remembered.
        Assert.Equal("k6", p.Pick(items, null));
        Assert.Equal("k1", p.Pick(items, null));
    }

    [Fact]
    public void Memory_is_at_most_twenty()
    {
        var items = Items(100);
        var p = First();
        var picked = Enumerable.Range(0, 21).Select(_ => p.Pick(items, null)!).ToList();
        Assert.Equal(20, picked.Take(20).Distinct().Count());
        Assert.Equal("k21", picked[20]);
        Assert.Equal("k1", p.Pick(items, null)); // k1 was the 22nd pick; only 20 are remembered (k2..k21)
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(7, 3)]
    public void Memory_never_exceeds_half_of_what_is_shown(int count, int cap)
    {
        var items = Items(count);
        var p = First();
        for (int i = 0; i < cap; i++) p.Pick(items, null);
        // After 'cap' picks the first pick is still remembered, so it is skipped...
        Assert.NotEqual("k1", p.Pick(items, null));
        // ...and the list never runs dry however long we go.
        for (int i = 0; i < 50; i++) Assert.NotNull(p.Pick(items, null));
    }

    [Fact]
    public void Picks_come_only_from_the_shown_list()
    {
        var p = new RandomPicker();
        var shown = new[] { "k2", "k4" }; // e.g. what a search left
        for (int i = 0; i < 50; i++) Assert.Contains(p.Pick(shown, null), shown);
    }

    [Fact]
    public void Removed_items_in_memory_cause_no_trouble()
    {
        var p = First();
        p.Pick(["k1", "k2", "k3", "k4"], null);
        p.Pick(["k1", "k2", "k3", "k4"], null);
        var left = new[] { "k3", "k4" };           // k1 and k2 are gone
        Assert.Equal("k3", p.Pick(left, null));
        Assert.Equal("k4", p.Pick(left, "k3"));
        Assert.Null(p.Pick([], null));
    }

    [Fact]
    public void Separate_pickers_have_separate_memories()
    {
        var albums = First();
        var artists = First();
        var items = Items(10);
        Assert.Equal("k1", albums.Pick(items, null));
        Assert.Equal("k1", artists.Pick(items, null)); // not skipped: artists never saw k1
        Assert.Equal("k2", albums.Pick(items, null));
    }

    [Fact]
    public void No_genre_is_never_picked_when_there_is_another_choice()
    {
        var p = new RandomPicker();
        var items = new[] { "Rock", "No Genre", "Jazz" };
        for (int i = 0; i < 100; i++) Assert.NotEqual("No Genre", p.Pick(items, null, avoid: "No Genre"));
    }

    [Fact]
    public void No_genre_is_picked_when_it_is_the_only_item()
    {
        Assert.Equal("No Genre", First().Pick(["No Genre"], "No Genre", avoid: "No Genre"));
        Assert.Equal("No Genre", First().Pick(["No Genre"], null, avoid: "No Genre"));
    }

    [Fact]
    public void When_every_choice_is_recent_the_oldest_rule_gives_way_not_the_current_rule()
    {
        var p = First();
        var items = new[] { "a", "b", "c" }; // cap 1
        Assert.Equal("a", p.Pick(items, null));
        Assert.Equal("b", p.Pick(items, "a"));
        Assert.Equal("a", p.Pick(items, "c")); // b is recent, a is allowed again
    }
}
