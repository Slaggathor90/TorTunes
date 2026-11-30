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

    [Fact]
    public void Recently_played_is_newest_first_and_lists_each_song_once()
    {
        _history.Record(Id(1), T0);
        _history.Record(Id(2), T0.AddMinutes(1));
        _history.Record(Id(1), T0.AddMinutes(2)); // played again: moves to the top, still once
        _history.Record(Id(3), T0.AddMinutes(3));

        var recent = _history.RecentlyPlayed();
        Assert.Equal([Id(3), Id(1), Id(2)], recent.Select(p => p.TrackId));
        Assert.Equal(T0.AddMinutes(2), recent[1].LastPlayedUtc);
        Assert.Equal(2, recent[1].Plays);
    }

    [Fact]
    public void Recently_played_keeps_only_the_limit()
    {
        for (int i = 0; i < 4; i++) _history.Record(Id(i + 1), T0.AddMinutes(i));
        Assert.Equal([Id(4), Id(3)], _history.RecentlyPlayed(limit: 2).Select(p => p.TrackId));
    }

    [Fact]
    public void Most_played_orders_by_count_then_most_recent()
    {
        _history.Record(Id(1), T0);
        _history.Record(Id(2), T0.AddMinutes(1));
        _history.Record(Id(2), T0.AddMinutes(2));
        _history.Record(Id(3), T0.AddMinutes(3));
        _history.Record(Id(3), T0.AddMinutes(4));
        _history.Record(Id(3), T0.AddMinutes(5));
        _history.Record(Id(4), T0.AddMinutes(6)); // 1 play, but more recent than song 1

        var most = _history.MostPlayed();
        Assert.Equal([Id(3), Id(2), Id(4), Id(1)], most.Select(p => p.TrackId));
        Assert.Equal([3, 2, 1, 1], most.Select(p => p.Plays));
    }

    [Fact]
    public void Plays_survive_a_rescan_and_go_when_the_song_leaves_the_library()
    {
        _history.Record(Id(1), T0);
        _history.Record(Id(2), T0);
        _list[0].Title = "T1 edited";
        _tracks.Upsert([_list[0]]); // what a rescan after a tag edit does
        Assert.Contains(_history.RecentlyPlayed(), p => p.TrackId == Id(1));

        _tracks.DeleteByPaths([_list[1].Path]);
        Assert.DoesNotContain(_history.RecentlyPlayed(), p => p.TrackId == Id(2));
        _history.Record(Id(2), T0); // a play for a song that's gone is ignored
        Assert.DoesNotContain(_history.MostPlayed(), p => p.TrackId == Id(2));
    }
}
