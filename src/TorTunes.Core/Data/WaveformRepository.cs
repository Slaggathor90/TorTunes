using Dapper;

namespace TorTunes.Core.Data;

/// <summary>
/// Cached waveforms for the JM21 player, keyed by audio hash so tag edits never recalculate them.
/// An empty one means "tried and failed": it isn't tried again on every sync.
/// </summary>
public sealed class WaveformRepository(LibraryDb db)
{
    public byte[]? Get(string audioHash)
    {
        using var c = db.Open();
        return c.ExecuteScalar<byte[]?>("SELECT data FROM waveforms WHERE audio_hash = @audioHash", new { audioHash });
    }

    /// <summary>All cached waveforms for these hashes (missing ones left out).</summary>
    public Dictionary<string, byte[]> GetMany(IEnumerable<string> audioHashes)
    {
        var wanted = audioHashes.ToHashSet();
        using var c = db.Open();
        return c.Query<(string Hash, byte[] Data)>("SELECT audio_hash, data FROM waveforms")
            .Where(r => wanted.Contains(r.Hash)).ToDictionary(r => r.Hash, r => r.Data);
    }

    /// <summary>Which of these hashes already have a waveform (an empty one counts).</summary>
    public HashSet<string> Known(IEnumerable<string> audioHashes)
    {
        var wanted = audioHashes.ToHashSet();
        using var c = db.Open();
        return c.Query<string>("SELECT audio_hash FROM waveforms").Where(wanted.Contains).ToHashSet();
    }

    public void Set(string audioHash, byte[] data)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO waveforms(audio_hash, data) VALUES (@audioHash, @data) ON CONFLICT(audio_hash) DO UPDATE SET data = excluded.data",
            new { audioHash, data });
    }
}
