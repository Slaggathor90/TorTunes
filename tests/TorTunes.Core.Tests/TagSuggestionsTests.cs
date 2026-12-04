using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

public class TagSuggestionsTests
{
    private static Track T(string artist, string album, string albumArtist = "", int track = 0, int trackTotal = 0,
        int disc = 0, int discTotal = 0, string composer = "") => new()
    {
        Artist = artist, Album = album, AlbumArtist = albumArtist, TrackNo = track, TrackTotal = trackTotal,
        DiscNo = disc, DiscTotal = discTotal, Composer = composer,
    };

    [Fact]
    public void Names_merge_fields_and_keep_the_most_common_spelling()
    {
        var tracks = new[]
        {
            T("Aurora", "A"), T("Aurora", "B"), T("AURORA", "C"),
            T("Someone", "D", albumArtist: "Various Artists"), T(" ", "E"),
        };
        var names = TagSuggestions.Names(tracks, t => t.Artist, t => t.AlbumArtist);
        Assert.Equal(["Aurora", "Someone", "Various Artists"], names);
    }

    [Fact]
    public void Filter_puts_starts_first_then_word_starts_then_the_rest()
    {
        string[] names = ["Arcade Fire", "Fire Inc", "Bonfire", "Nothing"];
        Assert.Equal(["Fire Inc", "Arcade Fire", "Bonfire"], TagSuggestions.Filter(names, "fire"));
        Assert.Equal(4, TagSuggestions.Filter(names, " ").Count);
    }

    [Fact]
    public void Album_tracks_match_on_album_artist_or_artist_ignoring_case()
    {
        var tracks = new[]
        {
            T("X", "Hits", albumArtist: "Various Artists"),
            T("Y", "hits", albumArtist: "various artists"),
            T("Z", "Hits"),
        };
        Assert.Equal(2, TagSuggestions.AlbumTracks(tracks, [T("", "HITS", albumArtist: "Various Artists")]).Count());
        Assert.Single(TagSuggestions.AlbumTracks(tracks, [T("Z", "Hits")]));
    }

    [Fact]
    public void Disc_suggestions_come_from_the_album()
    {
        var album = new[]
        {
            T("A", "Live", track: 1, disc: 1), T("A", "Live", track: 1, disc: 2, discTotal: 2), T("A", "Live", track: 1, disc: 3),
        };
        Assert.Equal(["1", "2", "3"], TagSuggestions.DiscNumbers(album));
        // The tagged count first, then the highest disc number.
        Assert.Equal(["2", "3"], TagSuggestions.DiscTotals(album));
    }

    [Fact]
    public void Track_totals_use_tags_then_the_count_on_that_disc()
    {
        var album = new[]
        {
            T("A", "Live", track: 1, trackTotal: 12, disc: 1), T("A", "Live", track: 2, trackTotal: 12, disc: 1),
            T("A", "Live", track: 1, disc: 2), T("A", "Live", track: 5, disc: 2),
        };
        Assert.Equal(["12"], TagSuggestions.TrackTotals(album, 1).Take(1));
        Assert.Equal(["5"], TagSuggestions.TrackTotals(album, 2));
        // Whole album: 4 songs, highest number 5.
        Assert.Equal(["12", "5"], TagSuggestions.TrackTotals(album, 0));
    }
}
