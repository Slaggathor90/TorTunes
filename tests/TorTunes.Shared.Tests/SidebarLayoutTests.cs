using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class SidebarLayoutTests
{
    private static readonly string[] DefaultOrder = ["recent", "played", "mostplayed", "favorites", "albums", "artists", "genres", "songs"];

    [Fact]
    public void Empty_or_missing_text_gives_every_page_on_in_default_order()
    {
        foreach (var saved in new[] { null, "", "   ", ",," })
        {
            var layout = SidebarLayout.Parse(saved);
            Assert.Equal(DefaultOrder, layout.Select(l => l.Entry.Tag));
            Assert.All(layout, l => Assert.True(l.On));
        }
    }

    [Fact]
    public void Saved_order_and_hidden_pages_are_kept()
    {
        var layout = SidebarLayout.Parse("songs,-played,albums");
        Assert.Equal(["songs", "played", "albums"], layout.Take(3).Select(l => l.Entry.Tag));
        Assert.False(layout[1].On);
        Assert.True(layout[0].On);
    }

    [Fact]
    public void Pages_missing_from_the_saved_text_are_added_at_the_end_and_on()
    {
        var layout = SidebarLayout.Parse("songs,albums");
        Assert.Equal(8, layout.Count);
        Assert.Equal(["songs", "albums"], layout.Take(2).Select(l => l.Entry.Tag));
        Assert.All(layout.Skip(2), l => Assert.True(l.On));
    }

    [Fact]
    public void Unknown_and_repeated_tags_are_ignored()
    {
        var layout = SidebarLayout.Parse("nonsense,songs,songs,-songs,albums");
        Assert.Equal(8, layout.Count);
        Assert.Equal(layout.Count, layout.Select(l => l.Entry.Tag).Distinct().Count());
        Assert.Equal("songs", layout[0].Entry.Tag);
        Assert.True(layout[0].On); // the first mention wins
    }

    [Fact]
    public void Hiding_everything_falls_back_to_the_default()
    {
        var all = string.Join(',', DefaultOrder.Select(t => "-" + t));
        var layout = SidebarLayout.Parse(all);
        Assert.Equal(DefaultOrder, layout.Select(l => l.Entry.Tag));
        Assert.All(layout, l => Assert.True(l.On));
    }

    [Fact]
    public void Serialize_then_parse_gives_the_same_layout()
    {
        var items = new (string, bool)[] { ("genres", true), ("recent", false), ("albums", true) };
        var text = SidebarLayout.Serialize(items);
        Assert.Equal("genres,-recent,albums", text);
        var back = SidebarLayout.Parse(text);
        Assert.Equal(["genres", "recent", "albums"], back.Take(3).Select(l => l.Entry.Tag));
        Assert.Equal([true, false, true], back.Take(3).Select(l => l.On));
    }
}
