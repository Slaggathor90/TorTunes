using System.Diagnostics;

namespace TorTunes.Sync;

/// <summary>
/// Estimated time left for the file-writing part of a sync: the data still to write divided by the average speed so
/// far. The planner only estimates how big converted files will be, so the data left is corrected by how the real
/// sizes compared with the estimates for the files already done.
/// </summary>
public sealed class SyncEta
{
    /// <summary>Don't guess before this much time has passed and at least one file is written.</summary>
    public static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(3);

    private readonly Stopwatch _clock = new();
    private long _estimatedTotal, _estimatedDone, _actualDone;

    public SyncEta(long estimatedTotalBytes) => _estimatedTotal = Math.Max(0, estimatedTotalBytes);

    public void Start() => _clock.Start();

    /// <summary>A file was written: what the plan expected and what it really took.</summary>
    public void FileDone(long estimatedBytes, long actualBytes)
    {
        _estimatedDone += Math.Max(0, estimatedBytes);
        _actualDone += Math.Max(0, actualBytes);
    }

    /// <summary>A file failed: it won't be written, so it's no longer part of the work left.</summary>
    public void FileSkipped(long estimatedBytes) => _estimatedTotal = Math.Max(_estimatedDone, _estimatedTotal - Math.Max(0, estimatedBytes));

    /// <summary>Average bytes written per second since writing started.</summary>
    public double BytesPerSecond => _clock.Elapsed.TotalSeconds > 0 ? _actualDone / _clock.Elapsed.TotalSeconds : 0;

    public TimeSpan? Remaining => RemainingAfter(_clock.Elapsed);

    public TimeSpan? RemainingAfter(TimeSpan elapsed) => Compute(_estimatedTotal, _estimatedDone, _actualDone, elapsed);

    /// <summary>Null while there isn't enough to go on yet.</summary>
    public static TimeSpan? Compute(long estimatedTotal, long estimatedDone, long actualDone, TimeSpan elapsed)
    {
        if (elapsed < WarmUp || estimatedDone <= 0 || actualDone <= 0) return null;
        var speed = actualDone / elapsed.TotalSeconds;                      // average transfer speed (bytes/s)
        var sizeRatio = (double)actualDone / estimatedDone;                  // real size vs. the plan's estimate
        var bytesLeft = Math.Max(0, estimatedTotal - estimatedDone) * sizeRatio; // data still to write
        return TimeSpan.FromSeconds(bytesLeft / speed);
    }

    /// <summary>"About 12 min left", "About 1 h 5 min left", "Less than a minute left".</summary>
    public static string Describe(TimeSpan left)
    {
        if (left < TimeSpan.FromMinutes(1)) return "Less than a minute left";
        var minutes = (int)Math.Ceiling(left.TotalMinutes);
        if (minutes < 60) return $"About {minutes} min left";
        return minutes % 60 == 0 ? $"About {minutes / 60} h left" : $"About {minutes / 60} h {minutes % 60} min left";
    }
}
