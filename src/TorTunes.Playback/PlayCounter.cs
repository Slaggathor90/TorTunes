using TorTunes.Core.Models;

namespace TorTunes.Playback;

/// <summary>
/// Follows what plays. <see cref="Started"/> fires as soon as a song starts (Recently Played). <see cref="Counted"/>
/// fires once it has actually been playing (not paused) for half its length or 2 minutes, whichever comes first
/// (Most Played). Each start of a song can count once. Times are passed in so the rules can be tested without waiting.
/// </summary>
public sealed class PlayCounter
{
    public static readonly TimeSpan MaxThreshold = TimeSpan.FromMinutes(2);
    /// <summary>Used when a song's length isn't known.</summary>
    public static readonly TimeSpan UnknownLengthThreshold = TimeSpan.FromSeconds(30);

    private Track? _track;
    private TimeSpan _listened;
    private DateTime? _playingSince;
    private bool _counted;

    /// <summary>Raised the moment a song starts, however briefly it then plays.</summary>
    public event Action<Track, DateTime>? Started;
    /// <summary>Raised once per start of a song, when it has been listened to long enough.</summary>
    public event Action<Track, DateTime>? Counted;

    public static TimeSpan Threshold(Track t)
    {
        if (t.DurationMs <= 0) return UnknownLengthThreshold;
        var half = TimeSpan.FromMilliseconds(t.DurationMs / 2.0);
        return half < MaxThreshold ? half : MaxThreshold;
    }

    /// <summary>A song started (or started again). <paramref name="playing"/> is false if it starts paused.</summary>
    public void TrackStarted(Track? track, DateTime now, bool playing)
    {
        Update(now);
        _track = track;
        _listened = TimeSpan.Zero;
        _counted = false;
        _playingSince = playing && track != null ? now : null;
        if (track != null) Started?.Invoke(track, now);
    }

    /// <summary>Playback was resumed (true) or paused/stopped (false).</summary>
    public void SetPlaying(bool playing, DateTime now)
    {
        if (playing)
        {
            if (_track != null) _playingSince ??= now;
            return;
        }
        Update(now);
        if (_playingSince is { } since) _listened += now - since;
        _playingSince = null;
    }

    /// <summary>Call regularly while playing; raises <see cref="Counted"/> when the threshold is reached.</summary>
    public void Update(DateTime now)
    {
        if (_track == null || _counted) return;
        var total = _listened + (_playingSince is { } since && now > since ? now - since : TimeSpan.Zero);
        if (total < Threshold(_track)) return;
        _counted = true;
        Counted?.Invoke(_track, now);
    }
}
