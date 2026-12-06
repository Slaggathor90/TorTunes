using TorTunes.Core.Lookup;

namespace TorTunes.Core.Tests;

public class LookupTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    // ---- MusicBrainz parsing (real responses saved from musicbrainz.org) ----

    [Fact]
    public void Search_results_become_candidates()
    {
        var list = MusicBrainzParser.ParseSearch(Fixture("mb-search.json"));
        Assert.Equal(8, list.Count);
        var first = list[0];
        Assert.Equal("6ecc1689-b60a-4eb3-9a21-d9e162b55e25", first.Id);
        Assert.Equal("Silent Alarm", first.Title);
        Assert.Equal("f3f82b80-b2c5-3151-be53-5cb5803860e0", first.ReleaseGroupId);
        Assert.Equal("Bloc Party", first.ArtistCredit);
        Assert.Equal("Album Official", first.Type);
        Assert.Equal("XE", first.Country);
        Assert.Equal(2005, first.Year);
        Assert.Equal("V2", first.Label);
        Assert.Equal("CD", first.Format);
        Assert.Equal(13, first.TrackCount);
        Assert.Equal(LookupSource.MusicBrainz, first.Source);
        Assert.Equal("Silent Alarm  [CD]", first.DisplayTitle);

        var digital = list[1];
        Assert.Equal("Digital Media", digital.Format);
        Assert.StartsWith("Silent Alarm  [Digital Media, explicit lyrics", digital.DisplayTitle);
        Assert.Equal(14, digital.TrackCount);
        Assert.Equal("CD + DVD", list[3].Format); // two different media
    }

    [Fact]
    public void Release_details_have_tracks_genres_composers_and_label()
    {
        var r = MusicBrainzParser.ParseRelease(Fixture("mb-release.json"));
        Assert.Equal("Silent Alarm", r.Title);
        Assert.Equal("Bloc Party", r.ArtistCredit);
        Assert.Equal("V2", r.Label);
        Assert.Equal(2005, r.Year);
        Assert.Equal(1, r.DiscCount);
        Assert.True(r.HasFrontCover);
        Assert.NotEmpty(r.ReleaseGroupId);
        Assert.NotEmpty(r.ArtistId);

        Assert.Equal(13, r.Tracks.Count);
        var t1 = r.Tracks[0];
        Assert.Equal((1, 1), (t1.Disc, t1.Number));
        Assert.Equal("Like Eating Glass", t1.Title);
        Assert.Equal("Bloc Party", t1.Artist);
        Assert.Equal(261986, t1.LengthMs);
        Assert.NotEmpty(t1.RecordingId);
        Assert.Contains("Kele Okereke", t1.Composer);
        Assert.Equal(13, r.Tracks[^1].Number);

        // Most-voted genre first, display-cased.
        Assert.Equal("Indie Rock", r.Genres[0]);
        Assert.Contains("Dance-Punk", r.Genres);
        Assert.Contains("Post-Punk Revival", r.Genres);
    }

    [Fact]
    public void Multi_disc_release_numbers_tracks_per_disc()
    {
        var r = MusicBrainzParser.ParseRelease(Fixture("mb-release-2disc.json"));
        Assert.Equal(2, r.DiscCount);
        Assert.Equal(r.Tracks.Count, r.TracksOnDisc(1) + r.TracksOnDisc(2));
        var disc2 = r.Tracks.Where(t => t.Disc == 2).ToList();
        Assert.NotEmpty(disc2);
        Assert.Equal(1, disc2[0].Number);
    }

    [Theory]
    [InlineData("dance-punk", "Dance-Punk")]
    [InlineData("indie rock", "Indie Rock")]
    [InlineData("uk garage", "UK Garage")]
    [InlineData("drum and bass", "Drum and Bass")]
    [InlineData("r&b", "R&B")]
    [InlineData("hip hop", "Hip Hop")]
    public void Genre_names_are_display_cased(string raw, string expected) => Assert.Equal(expected, LookupText.GenreName(raw));

    [Fact]
    public void Search_query_is_escaped()
    {
        Assert.Equal("release:\"Silent Alarm\" AND artist:\"Bloc Party\"", MusicBrainzClient.BuildQuery("Bloc Party", "Silent Alarm"));
        Assert.Equal("release:\"Say \\\"Hi\\\"\" AND tracks:12", MusicBrainzClient.BuildQuery(" ", "Say \"Hi\"", 12));
        Assert.Equal("", MusicBrainzClient.BuildQuery("", ""));
    }

    [Fact]
    public void Loose_title_comparison_ignores_case_punctuation_and_accents()
    {
        Assert.True(LookupText.SameTitle("She's Hearing Voices", "shes hearing voices"));
        Assert.True(LookupText.SameTitle("Café", "cafe"));
        Assert.False(LookupText.SameTitle("Luno", "Plans"));
    }

    // ---- AcoustID ----

    private const string AcoustIdOk = """
    {"status":"ok","results":[
      {"id":"a1","score":0.97,"recordings":[
        {"id":"rec-1","title":"Like Eating Glass","artists":[{"id":"x","name":"Bloc Party"}],
         "releases":[
           {"id":"rel-cd","title":"Silent Alarm","country":"GB","date":{"year":2005,"month":2,"day":14},"track_count":13,"medium_count":1,
            "mediums":[{"position":1,"format":"CD","track_count":13,"tracks":[{"id":"t1","position":1,"title":"Like Eating Glass"}]}]},
           {"id":"rel-best","title":"Greatest Hits","date":{"year":2012},"track_count":20,"medium_count":1,
            "artists":[{"name":"Bloc Party"}],
            "mediums":[{"position":1,"format":"CD","track_count":20,"tracks":[{"id":"t2","position":7,"title":"Like Eating Glass"}]}]}
         ]}
      ]},
      {"id":"a2","score":0.31,"recordings":[{"id":"rec-wrong","title":"Something Else","releases":[]}]}
    ]}
    """;

    [Fact]
    public void AcoustId_response_is_parsed()
    {
        var m = AcoustIdParser.Parse(AcoustIdOk);
        Assert.Equal(2, m.Count);
        Assert.Equal(0.97, m[0].Score, 3);
        Assert.Equal("rec-1", m[0].RecordingId);
        Assert.Equal("Bloc Party", m[0].Artist);
        Assert.Equal(2, m[0].Releases.Count);
        var cd = m[0].Releases[0];
        Assert.Equal(("rel-cd", "2005-02-14", 13, "CD", 1, 1), (cd.ReleaseId, cd.Date, cd.TrackCount, cd.Format, cd.Disc, cd.Position));
        Assert.Equal(7, m[0].Releases[1].Position);
        Assert.Equal("2012", m[0].Releases[1].Date);
    }

    [Theory]
    [InlineData("""{"status":"error","error":{"code":4,"message":"invalid API key"}}""", "API key")]
    [InlineData("""{"status":"error","error":{"code":3,"message":"invalid fingerprint"}}""", "invalid fingerprint")]
    [InlineData("<html>oops</html>", "couldn't read")]
    public void AcoustId_errors_become_readable_messages(string json, string expected)
    {
        var ex = Assert.Throws<LookupException>(() => AcoustIdParser.Parse(json));
        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static AcoustIdMatch Match(string rec, double score, params (string release, int tracks)[] releases) =>
        new(score, rec, rec, "Artist", releases.Select(r => new AcoustIdRelease(r.release, r.release, "Artist", "GB", "2005", r.tracks, "CD", 1, 1)).ToList());

    [Fact]
    public void AcoustId_candidates_rank_releases_by_files_found_then_track_count()
    {
        IReadOnlyList<IReadOnlyList<AcoustIdMatch>> perFile =
        [
            [Match("r1", 0.9, ("album", 3), ("compilation", 20), ("deluxe", 5))],
            [Match("r2", 0.9, ("album", 3), ("deluxe", 5))],
            [Match("r3", 0.9, ("album", 3), ("deluxe", 5)), Match("noise", 0.2, ("junk", 3))],
        ];
        var c = AcoustIdParser.Aggregate(perFile);
        Assert.Equal(["album", "deluxe", "compilation"], c.Select(x => x.Id));
        Assert.Equal(3, c[0].FilesMatched);
        Assert.All(c, x => Assert.Equal(LookupSource.AcoustId, x.Source));
        Assert.DoesNotContain(c, x => x.Id == "junk"); // low score ignored

        var ids = AcoustIdParser.RecordingIds(perFile);
        Assert.Equal(["r3"], ids[2]);
    }

    [Fact]
    public async Task Fingerprint_is_made_with_ffmpeg_and_is_stable()
    {
        // Homebrew's ffmpeg is built without chromaprint; the app's own build has it (MAC-PLAN step 6). Until that exists on the Mac, skip.
        if (!TestAudio.Run(TorTunes.Core.Audio.FfmpegLocator.Require(), "-hide_banner -muxers").Contains("chromaprint")) return;
        using var dir = new TempDir();
        var path = TestAudio.Make(dir.Sub("a.flac"), "flac", seconds: 15, freq: 523);
        var a = await Fingerprinter.ComputeAsync(path);
        var b = await Fingerprinter.ComputeAsync(path);
        Assert.True(a.Length > 20, a);
        Assert.Equal(a, b);
        Assert.Matches("^[A-Za-z0-9_-]+$", a); // URL-safe base64, what AcoustID expects
    }

    // ---- Lining files up with tracks ----

    private static List<ReleaseTrack> Tracks(params string[] titles) =>
        titles.Select((t, i) => new ReleaseTrack { Disc = 1, Number = i + 1, Title = t, LengthMs = 200_000 + i * 1000, RecordingId = $"rec-{i + 1}" }).ToList();

    private static AlignFile F(int index, int track, string title, string? file = null, long ms = 0, params string[] recs) =>
        new(index, 0, track, title, ms, file ?? $"{index:00}.flac", recs.Length > 0 ? recs.ToHashSet() : null);

    private static List<(string? Track, int? File)> Pairs(List<AlignSlot> slots) =>
        slots.Select(s => (s.Track?.Title, s.File)).ToList();

    [Fact]
    public void Numbered_files_pair_with_their_tracks_and_extras_go_last()
    {
        var tracks = Tracks("One", "Two", "Three");
        var files = new[] { F(0, 3, "Three"), F(1, 1, "One"), F(2, 2, "Two"), F(3, 4, "Bonus"), F(4, 5, "Bonus 2") };
        var slots = TrackAligner.Align(tracks, files);
        Assert.Equal([("One", 1), ("Two", 2), ("Three", 0), (null, 3), (null, 4)], Pairs(slots));
    }

    [Fact]
    public void Untagged_files_pair_in_file_name_order()
    {
        var tracks = Tracks("One", "Two", "Three");
        var files = new[] { F(0, 0, "", "c.flac"), F(1, 0, "", "a.flac"), F(2, 0, "", "b.flac") };
        Assert.Equal([("One", 1), ("Two", 2), ("Three", 0)], Pairs(TrackAligner.Align(tracks, files)));
    }

    [Fact]
    public void Wrong_track_number_is_fixed_by_title()
    {
        var tracks = Tracks("One", "Two", "Three");
        // File 0 says it's track 2 but it's called "Three" and is far too long for track 2.
        var files = new[] { F(0, 2, "Three", ms: 400_000), F(1, 1, "One"), F(2, 3, "Two") };
        Assert.Equal([("One", 1), ("Two", 2), ("Three", 0)], Pairs(TrackAligner.Align(tracks, files)));
    }

    [Fact]
    public void AcoustId_recording_match_beats_tags()
    {
        var tracks = Tracks("One", "Two", "Three");
        var files = new[] { F(0, 1, "One", recs: "rec-3"), F(1, 2, "Two"), F(2, 3, "Three", recs: "rec-1") };
        Assert.Equal([("One", 2), ("Two", 1), ("Three", 0)], Pairs(TrackAligner.Align(tracks, files)));
    }

    [Fact]
    public void Missing_files_leave_tracks_empty()
    {
        var tracks = Tracks("One", "Two", "Three");
        var slots = TrackAligner.Align(tracks, [F(0, 3, "Three")]);
        Assert.Equal([("One", null), ("Two", null), ("Three", 0)], Pairs(slots));
    }

    [Fact]
    public void Moving_files_swaps_rows_and_can_add_or_drop_a_row_at_the_end()
    {
        var tracks = Tracks("One", "Two");
        var slots = TrackAligner.Align(tracks, [F(0, 1, "One"), F(1, 2, "Two")]);

        Assert.Equal(1, TrackAligner.MoveFile(slots, 0, +1));
        Assert.Equal([("One", 1), ("Two", 0)], Pairs(slots));

        Assert.Equal(2, TrackAligner.MoveFile(slots, 1, +1)); // past the end: new row without a track
        Assert.Equal([("One", 1), ("Two", null), (null, 0)], Pairs(slots));

        Assert.Equal(1, TrackAligner.MoveFile(slots, 2, -1)); // back up: the empty last row goes away
        Assert.Equal([("One", 1), ("Two", 0)], Pairs(slots));

        Assert.Equal(0, TrackAligner.MoveFile(slots, 0, -1)); // can't go above the first row
    }
}
