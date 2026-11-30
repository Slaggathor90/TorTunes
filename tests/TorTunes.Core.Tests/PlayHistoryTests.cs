using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.Core.Tests;

public class PlayHistoryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly LibraryDb _db;
    private readonly TrackRepository _tracks;
    private readonly PlayHistoryRepository _history;
    private readonly List<Track> _list;
    private static readonly DateTime T0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    public PlayHistoryTests()
    {
        _db = new LibraryDb(_dir.Sub("db", "l.db"));
        var root = new RootRepository(_db).Add(_dir.Sub("Music"));
        _tracks = new TrackRepository(_db);
        _list = Enumerable.Range(1, 4).Select(i => new Track { RootId = root.Id, Path = _dir.Sub("Music", $"{i}.flac"), RelPath = $"{i}.flac", Title = $"T{i}" }).ToList();
        _tracks.Upsert(_list);
        _history = new PlayHistoryRepository(_db);
    }

    public void Dispose() => _dir.Dispose();

    private long Id(int n) => _list[n - 1].Id;

    /// <summary>Song n starts at <paramref name="at"/>; <paramref name="counted"/> means it was listened to long enough.</summary>
    private void Play(int n, DateTime at, bool counted = true)
    {
        var playId = _history.RecordStart(Id(n), at);
        Assert.NotEqual(0, playId);
        if (counted) _history.MarkCounted(playId, Id(n));
    }

    [Fact]
    public void Recently_played_includes_skipped_songs_newest_first_each_once()
    {
        Play(1, T0);
        Play(2, T0.AddMinutes(1), counted: false); // skipped straight away: still listed
        Play(1, T0.AddMinutes(2));                 // played again: moves to the top, still once
        Play(3, T0.AddMinutes(3), counted: false);

        var recent = _history.RecentlyPlayed();
        Assert.Equal([Id(3), Id(1), Id(2)], recent.Select(p => p.TrackId));
        Assert.Equal(T0.AddMinutes(2), recent[1].LastPlayedUtc);
        Assert.Equal([0, 2, 0], recent.Select(p => p.Plays)); // counted plays only
    }

    [Fact]
    public void Recently_played_keeps_only_the_limit()
    {
        for (int i = 0; i < 4; i++) Play(i + 1, T0.AddMinutes(i), counted: false);
        Assert.Equal([Id(4), Id(3)], _history.RecentlyPlayed(limit: 2).Select(p => p.TrackId));
    }

    [Fact]
    public void Most_played_counts_only_counted_plays_by_count_then_most_recent()
    {
        Play(1, T0);
        Play(2, T0.AddMinutes(1));
        Play(2, T0.AddMinutes(2));
        Play(3, T0.AddMinutes(3));
        Play(3, T0.AddMinutes(4));
        Play(3, T0.AddMinutes(5));
        Play(4, T0.AddMinutes(6));                   // 1 play, but more recent than song 1
        for (int i = 0; i < 5; i++) Play(1, T0.AddMinutes(7 + i), counted: false); // skips don't count

        var most = _history.MostPlayed();
        Assert.Equal([Id(3), Id(2), Id(4), Id(1)], most.Select(p => p.TrackId));
        Assert.Equal([3, 2, 1, 1], most.Select(p => p.Plays));
    }

    [Fact]
    public void A_song_only_ever_skipped_is_not_in_most_played()
    {
        Play(1, T0, counted: false);
        Assert.Contains(_history.RecentlyPlayed(), p => p.TrackId == Id(1));
        Assert.DoesNotContain(_history.MostPlayed(), p => p.TrackId == Id(1));
    }

    [Fact]
    public void Marking_counted_needs_the_matching_song()
    {
        var playId = _history.RecordStart(Id(1), T0);
        _history.MarkCounted(playId, Id(2)); // wrong song: ignored
        Assert.Empty(_history.MostPlayed());
    }

    [Fact]
    public void Plays_survive_a_rescan_and_go_when_the_song_leaves_the_library()
    {
        Play(1, T0);
        Play(2, T0);
        _list[0].Title = "T1 edited";
        _tracks.Upsert([_list[0]]); // what a rescan after a tag edit does
        Assert.Contains(_history.RecentlyPlayed(), p => p.TrackId == Id(1));

        _tracks.DeleteByPaths([_list[1].Path]);
        Assert.DoesNotContain(_history.RecentlyPlayed(), p => p.TrackId == Id(2));
        Assert.Equal(0, _history.RecordStart(Id(2), T0)); // a song that's gone isn't recorded
    }
}
