using Dapper;

namespace TorTunes.Core.Data;

/// <summary>A song in the play history: when it was last played and how many times in total.</summary>
public sealed record PlayStat(long TrackId, int Plays, DateTime LastPlayedUtc);

/// <summary>Records plays and answers Recently Played / Most Played.</summary>
public sealed class PlayHistoryRepository(LibraryDb db)
{
    public const int DefaultLimit = 100;

    /// <summary>Records one play. Ignored if the song is no longer in the library.</summary>
    public void Record(long trackId, DateTime playedUtc)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO plays(track_id, played_ticks) SELECT @trackId, @ticks WHERE EXISTS (SELECT 1 FROM tracks WHERE id = @trackId)",
            new { trackId, ticks = playedUtc.ToUniversalTime().Ticks });
    }

    /// <summary>The most recently played songs, newest first. A song played several times appears once, at its latest play.</summary>
    public List<PlayStat> RecentlyPlayed(int limit = DefaultLimit) => Query("""
        SELECT track_id, COUNT(*) AS plays, MAX(played_ticks) AS last_ticks FROM plays
        GROUP BY track_id ORDER BY last_ticks DESC, track_id LIMIT @limit
        """, limit);

    /// <summary>The songs played the most, most first; ties go to the one played most recently.</summary>
    public List<PlayStat> MostPlayed(int limit = DefaultLimit) => Query("""
        SELECT track_id, COUNT(*) AS plays, MAX(played_ticks) AS last_ticks FROM plays
        GROUP BY track_id ORDER BY plays DESC, last_ticks DESC, track_id LIMIT @limit
        """, limit);

    private List<PlayStat> Query(string sql, int limit)
    {
        using var c = db.Open();
        return c.Query<(long TrackId, long Plays, long LastTicks)>(sql, new { limit })
            .Select(r => new PlayStat(r.TrackId, (int)r.Plays, new DateTime(r.LastTicks, DateTimeKind.Utc)))
            .ToList();
    }
}
