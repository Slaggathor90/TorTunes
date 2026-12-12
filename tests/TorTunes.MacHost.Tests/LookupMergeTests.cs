using System.Text.Json;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.MacHost.Tests;

public class LookupMergeTests
{
    [Fact]
    public void Typed_fields_win_over_found_tags_and_used_tokens_are_dropped()
    {
        var song = new Track { Id = 7, Path = "/x/a.flac" };
        var other = new Track { Id = 8, Path = "/x/b.flac" };
        lock (LookupMethods.Collected)
            LookupMethods.Collected["tok"] = ([(song, new TagChanges { Title = "Found", Genre = "Found genre", Publisher = "Label" })], true);
        var typed = new List<(Track, TagChanges)> { (song, new TagChanges { Genre = "Typed genre" }), (other, new TagChanges { Album = "Only typed" }) };
        bool? folder = null;

        var merged = TagMethods.MergeLookups(typed, JsonDocument.Parse("""{"lookups":["tok","gone"]}""").RootElement, ref folder);

        var s = merged.Single(m => m.Track.Id == 7).Changes;
        Assert.Equal("Found", s.Title);
        Assert.Equal("Typed genre", s.Genre);
        Assert.Equal("Label", s.Publisher);
        Assert.Equal("Only typed", merged.Single(m => m.Track.Id == 8).Changes.Album);
        Assert.True(folder);
        Assert.False(LookupMethods.Collected.ContainsKey("tok"));
    }
}
