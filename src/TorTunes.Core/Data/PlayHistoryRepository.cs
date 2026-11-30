using Dapper;

namespace TorTunes.Core.Data;

/// <summary>A song in the play history: when it was last played and how many plays count for Most Played.</summary>
public sealed record PlayStat(long TrackId, int Plays, DateTime LastPlayedUtc);

/// <summary>
/// The play history. Every time a song starts it gets a row (Recently Played shows it straight away, so a song
/// skipped by mistake is easy to find again). The row is marked counted once the song has been listened to long
/// enough (see PlayCounter), and only counted plays make up Most Played.
/// </summary>
public sealed class PlayHistoryRepository(LibraryDb db)
{
    public const int DefaultLimit = 100;

    /// <summary>Records that a song started playing. Returns the play's id, or 0 if the song isn't in the library.</summary>
    public long RecordStart(long trackId, DateTime startedUtc)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long?>("""
            INSERT INTO plays(track_id, played_ticks, counted) SELECT @trackId, @ticks, 0
            WHERE EXISTS (SELECT 1 FROM tracks WHERE id = @trackId) RETURNING id
            """, new { trackId, ticks = startedUtc.ToUniversalTime().Ticks }) ?? 0;
    }

    /// <summary>The play was listened to long enough to count for Most Played.</summary>
    public void MarkCounted(long playId, long trackId)
    {
        using var c = db.Open();
        c.Execute("UPDATE plays SET counted = 1 WHERE id = @playId AND track_id = @trackId", new { playId, trackId });
    }

    /// <summary>
    /// The songs started most recently, newest first, however briefly they played. A song played several times
    /// appears once, at its latest start. <see cref="PlayStat.Plays"/> is its counted plays.
    /// </summary>
    public List<PlayStat> RecentlyPlayed(int limit = DefaultLimit) => Query("""
        SELECT track_id, SUM(counted) AS plays, MAX(played_ticks) AS last_ticks FROM plays
        GROUP BY track_id ORDER BY last_ticks DESC, track_id LIMIT @limit
        """, limit);

    /// <summary>The songs with the most counted plays, most first; ties go to the one played most recently.</summary>
    public List<PlayStat> MostPlayed(int limit = DefaultLimit) => Query("""
        SELECT track_id, COUNT(*) AS plays, MAX(played_ticks) AS last_ticks FROM plays WHERE counted = 1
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
