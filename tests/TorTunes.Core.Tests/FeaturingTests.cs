using TorTunes.Core.Tags;

namespace TorTunes.Core.Tests;

public class FeaturingTests
{
    [Theory]
    [InlineData("Run the Jewels feat. Zack de la Rocha", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Run the Jewels ft. Zack de la Rocha", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Run the Jewels ft Zack de la Rocha", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Run the Jewels Featuring Zack de la Rocha", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Run the Jewels (feat. Zack de la Rocha)", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Run the Jewels [ft. Zack de la Rocha]", "Close Your Eyes", "Run the Jewels", "Close Your Eyes (feat. Zack de la Rocha)")]
    [InlineData("Gorillaz feat. De La Soul & Gruff Rhys", "Superfast Jellyfish", "Gorillaz", "Superfast Jellyfish (feat. De La Soul & Gruff Rhys)")]
    [InlineData("DARKSIDE FEAT. Someone", "Heart", "DARKSIDE", "Heart (feat. Someone)")]
    public void Featured_artist_moves_into_the_title(string artist, string title, string newArtist, string newTitle)
    {
        Assert.Equal((newArtist, newTitle), Featuring.MoveToTitle(artist, title));
    }

    [Theory]
    [InlineData("Simon & Garfunkel")]
    [InlineData("Bloc Party")]
    [InlineData("Daft Punk")]          // "ft" inside a word
    [InlineData("Feature Creature")]   // starts with "Feat"
    [InlineData("David Bowie with Queen")]
    [InlineData("")]
    public void Artists_without_a_featured_credit_are_left_alone(string artist)
    {
        Assert.Equal((artist, "Song"), Featuring.MoveToTitle(artist, "Song"));
        Assert.False(Featuring.HasFeatured(artist));
    }

    [Theory]
    [InlineData("Song (feat. Guest)")]
    [InlineData("Song [ft. Guest]")]
    [InlineData("Song feat. Guest")]
    public void Title_that_already_credits_the_guest_is_not_doubled(string title)
    {
        Assert.Equal(("Main", title), Featuring.MoveToTitle("Main feat. Guest", title));
    }

    [Fact]
    public void Running_it_twice_changes_nothing_more()
    {
        var once = Featuring.MoveToTitle("Main feat. Guest", "Song");
        Assert.Equal(once, Featuring.MoveToTitle(once.Artist, once.Title));
    }
}
