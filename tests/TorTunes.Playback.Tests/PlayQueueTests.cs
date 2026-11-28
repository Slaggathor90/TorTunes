using TorTunes.Core.Models;

namespace TorTunes.Playback.Tests;

public class PlayQueueTests
{
    private static List<Track> Tracks(int n) =>
        Enumerable.Range(1, n).Select(i => new Track { Id = i, Title = $"T{i}", Path = $@"C:\m\{i}.flac" }).ToList();

    private static string Ids(IEnumerable<Track> t) => string.Join(",", t.Select(x => x.Id));

    [Fact]
    public void Advance_and_back_walk_the_queue()
    {
        var q = new PlayQueue();
        q.SetQueue(Tracks(3), 0);
        Assert.Equal(1, q.Current!.Id);
        Assert.Equal(2, q.Advance(false)!.Id);
        Assert.Equal(3, q.Advance(false)!.Id);
        Assert.Null(q.Advance(false));
        Assert.Equal(3, q.Current!.Id);
        Assert.Equal(2, q.Back()!.Id);
    }

    [Fact]
    public void Repeat_all_wraps_and_repeat_one_repeats_only_on_auto_advance()
    {
        var q = new PlayQueue();
        q.SetQueue(Tracks(2), 1);
        q.Repeat = RepeatMode.All;
        Assert.Equal(1, q.PeekNext(true)!.Id);
        Assert.Equal(1, q.Advance(true)!.Id);

        q.Repeat = RepeatMode.One;
        Assert.Equal(1, q.PeekNext(true)!.Id);
        Assert.Equal(1, q.Advance(true)!.Id);
        Assert.Equal(2, q.Advance(false)!.Id); // pressing Next still moves on
    }

    [Fact]
    public void Play_next_inserts_after_current_and_add_appends()
    {
        var q = new PlayQueue();
        q.SetQueue(Tracks(3), 0);
        q.PlayNext([new Track { Id = 10 }]);
        q.Add([new Track { Id = 20 }]);
        Assert.Equal("1,10,2,3,20", Ids(q.Items));
        Assert.Equal("10,2,3,20", Ids(q.UpNext));
    }

    [Fact]
    public void Move_keeps_the_current_track_current()
    {
        var q = new PlayQueue();
        q.SetQueue(Tracks(4), 1); // current = 2
        q.Move(3, 0);             // 4,1,2,3
        Assert.Equal("4,1,2,3", Ids(q.Items));
        Assert.Equal(2, q.Current!.Id);
        q.Move(2, 3);             // move current to the end
        Assert.Equal(2, q.Current!.Id);
        Assert.Equal(3, q.Index);
    }

    [Fact]
    public void Shuffle_keeps_current_first_and_unshuffle_restores_order()
    {
        var q = new PlayQueue(new Random(42));
        q.SetQueue(Tracks(20), 5); // current = 6
        q.SetShuffle(true);
        Assert.Equal(6, q.Current!.Id);
        Assert.Equal(0, q.Index);
        Assert.Equal(20, q.Items.Select(t => t.Id).Distinct().Count());
        Assert.NotEqual(Ids(Tracks(20)), Ids(q.Items));

        q.Advance(false);
        var now = q.Current!.Id;
        q.SetShuffle(false);
        Assert.Equal(Ids(Tracks(20)), Ids(q.Items));
        Assert.Equal(now, q.Current!.Id);
    }

    [Fact]
    public void Remove_before_current_shifts_index()
    {
        var q = new PlayQueue();
        q.SetQueue(Tracks(4), 2); // current = 3
        q.RemoveAt(0);
        Assert.Equal(3, q.Current!.Id);
        q.RemoveAt(q.Index);      // remove the current one
        Assert.Equal(4, q.Current!.Id);
    }
}
