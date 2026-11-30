using TorTunes.Core.Models;

namespace TorTunes.Playback.Tests;

public class PlayCounterTests
{
    private static readonly DateTime T0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly PlayCounter _counter = new();
    private readonly List<(Track Track, DateTime At)> _counted = [];
    private readonly List<(Track Track, DateTime At)> _started = [];

    public PlayCounterTests()
    {
        _counter.Counted += (t, at) => _counted.Add((t, at));
        _counter.Started += (t, at) => _started.Add((t, at));
    }

    private static Track Song(int seconds, string title = "Song") => new() { Title = title, DurationMs = seconds * 1000 };

    [Fact]
    public void Threshold_is_half_the_length_capped_at_two_minutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(90), PlayCounter.Threshold(Song(180)));
        Assert.Equal(TimeSpan.FromMinutes(2), PlayCounter.Threshold(Song(300)));
        Assert.Equal(TimeSpan.FromMinutes(2), PlayCounter.Threshold(Song(20 * 60)));
        Assert.Equal(PlayCounter.UnknownLengthThreshold, PlayCounter.Threshold(Song(0)));
    }

    [Fact]
    public void Every_start_is_reported_at_once_even_a_quick_skip()
    {
        var a = Song(200, "A");
        var b = Song(200, "B");
        _counter.TrackStarted(a, T0, playing: true);
        _counter.TrackStarted(b, T0.AddSeconds(0.5), playing: true); // A skipped after half a second
        Assert.Equal([(a, T0), (b, T0.AddSeconds(0.5))], _started);
        Assert.Empty(_counted);
    }

    [Fact]
    public void A_long_song_counts_after_two_minutes()
    {
        _counter.TrackStarted(Song(600), T0, playing: true);
        _counter.Update(T0.AddSeconds(119));
        Assert.Empty(_counted);
        _counter.Update(T0.AddSeconds(120));
        Assert.Single(_counted);
    }

    [Fact]
    public void Counts_once_after_half_the_song()
    {
        var song = Song(200);
        _counter.TrackStarted(song, T0, playing: true);
        _counter.Update(T0.AddSeconds(99));
        Assert.Empty(_counted);
        _counter.Update(T0.AddSeconds(100));
        _counter.Update(T0.AddSeconds(150));
        Assert.Equal([(song, T0.AddSeconds(100))], _counted);
    }

    [Fact]
    public void Paused_time_does_not_count()
    {
        _counter.TrackStarted(Song(200), T0, playing: true);
        _counter.SetPlaying(false, T0.AddSeconds(60));   // 60 s listened
        _counter.Update(T0.AddSeconds(500));             // long pause
        Assert.Empty(_counted);
        _counter.SetPlaying(true, T0.AddSeconds(500));
        _counter.Update(T0.AddSeconds(539));             // 99 s listened
        Assert.Empty(_counted);
        _counter.Update(T0.AddSeconds(540));             // 100 s
        Assert.Single(_counted);
    }

    [Fact]
    public void Skipping_before_the_threshold_does_not_count()
    {
        var a = Song(200, "A");
        var b = Song(200, "B");
        _counter.TrackStarted(a, T0, playing: true);
        _counter.TrackStarted(b, T0.AddSeconds(30), playing: true); // skipped A after 30 s
        _counter.Update(T0.AddSeconds(130));
        Assert.Equal([b], _counted.Select(c => c.Track));
    }

    [Fact]
    public void Gapless_change_counts_the_finished_song_at_the_moment_it_ends()
    {
        // No timer tick between reaching the threshold and the next song starting.
        var a = Song(10, "A");
        _counter.TrackStarted(a, T0, playing: true);
        _counter.TrackStarted(Song(200, "B"), T0.AddSeconds(10), playing: true);
        Assert.Equal([a], _counted.Select(c => c.Track));
    }

    [Fact]
    public void A_song_started_again_can_count_again()
    {
        var song = Song(60);
        _counter.TrackStarted(song, T0, playing: true);
        _counter.TrackStarted(song, T0.AddSeconds(60), playing: true); // repeat one
        _counter.Update(T0.AddSeconds(90));
        Assert.Equal(2, _counted.Count);
    }

    [Fact]
    public void Stopped_with_no_song_never_counts()
    {
        _counter.TrackStarted(null, T0, playing: false);
        _counter.SetPlaying(true, T0);
        _counter.Update(T0.AddHours(1));
        Assert.Empty(_counted);
        Assert.Empty(_started);
    }
}
