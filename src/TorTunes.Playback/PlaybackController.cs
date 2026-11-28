using TorTunes.Core.Models;

namespace TorTunes.Playback;

public enum PlayerState { Stopped, Playing, Paused }

/// <summary>Ties the queue to the audio engine: what plays next, previous/next, shuffle, repeat.</summary>
public sealed class PlaybackController : IDisposable
{
    private AudioEngine _engine;
    private bool _advancingFromEngine;

    public PlayQueue Queue { get; } = new();

    public PlayerState State { get; private set; } = PlayerState.Stopped;
    public Track? CurrentTrack { get; private set; }

    /// <summary>Raised (on a background thread) when the audible track changes.</summary>
    public event EventHandler? TrackChanged;
    /// <summary>Raised (on a background thread) when play/pause/stop state changes.</summary>
    public event EventHandler? StateChanged;
    /// <summary>Raised (on a background thread) when a track can't be played.</summary>
    public event EventHandler<string>? Error;

    public PlaybackController(OutputMode mode = OutputMode.Shared, int wasapiDevice = -1)
    {
        _wasapiDevice = wasapiDevice;
        _engine = CreateEngine(mode);
        Queue.Changed += (_, _) =>
        {
            if (!_advancingFromEngine) _engine.PrepareNext();
        };
    }

    public OutputMode Mode => _engine.Mode;
    public AudioEngine Engine => _engine;

    private AudioEngine CreateEngine(OutputMode mode)
    {
        var e = new AudioEngine(mode, _wasapiDevice);
        e.NextTrackProvider = () => Queue.PeekNext(auto: true);
        e.Advanced += _ =>
        {
            _advancingFromEngine = true;
            try { Queue.Advance(auto: true); }
            finally { _advancingFromEngine = false; }
        };
        e.TrackStarted += t =>
        {
            CurrentTrack = t;
            TrackChanged?.Invoke(this, EventArgs.Empty);
        };
        e.Ended += () => SetState(PlayerState.Stopped);
        return e;
    }

    private int _wasapiDevice;

    /// <summary>Switches output mode and/or exclusive-mode device, keeping the current track and position.</summary>
    public void SetOutputMode(OutputMode mode, int wasapiDevice = -1)
    {
        if (mode == _engine.Mode && wasapiDevice == _wasapiDevice) return;
        var track = CurrentTrack;
        var pos = _engine.Position;
        var wasPlaying = State == PlayerState.Playing;
        _engine.Dispose();
        _wasapiDevice = wasapiDevice;
        _engine = CreateEngine(mode);
        _engine.Volume = _volume;
        if (track != null && wasPlaying) PlayCurrent(pos);
    }

    public void PlayTracks(IReadOnlyList<Track> tracks, int startIndex = 0)
    {
        if (tracks.Count == 0) return;
        Queue.SetQueue(tracks, startIndex);
        PlayCurrent();
    }

    public void PlayQueueIndex(int index)
    {
        Queue.JumpTo(index);
        PlayCurrent();
    }

    private void PlayCurrent(TimeSpan startAt = default)
    {
        // Skip unplayable files instead of stopping the whole queue.
        for (int attempts = 0; attempts < Math.Max(1, Queue.Items.Count); attempts++)
        {
            var t = Queue.Current;
            if (t == null) break;
            try
            {
                _engine.Play(t, startAt);
                SetState(PlayerState.Playing);
                return;
            }
            catch (PlaybackException ex) when (ex.IsOutputError)
            {
                // The device is the problem, not the file: don't skip through the queue.
                Error?.Invoke(this, ex.Message);
                break;
            }
            catch (PlaybackException ex)
            {
                Error?.Invoke(this, ex.Message);
                if (Queue.Advance(auto: false) == null) break;
                startAt = default;
            }
        }
        _engine.Stop();
        SetState(PlayerState.Stopped);
    }

    public void TogglePlayPause()
    {
        switch (State)
        {
            case PlayerState.Playing:
                _engine.Pause();
                SetState(PlayerState.Paused);
                break;
            case PlayerState.Paused:
                _engine.Resume();
                SetState(PlayerState.Playing);
                break;
            case PlayerState.Stopped when Queue.Current != null:
                PlayCurrent();
                break;
        }
    }

    public void Next()
    {
        if (Queue.Advance(auto: false) != null) PlayCurrent();
        else Stop();
    }

    /// <summary>iTunes behaviour: more than 3 s in restarts the track, otherwise goes to the previous one.</summary>
    public void Previous()
    {
        if (_engine.Position > TimeSpan.FromSeconds(3) || Queue.Back() == null)
        {
            if (State != PlayerState.Stopped) _engine.Seek(TimeSpan.Zero);
            return;
        }
        PlayCurrent();
    }

    public void Stop()
    {
        _engine.Stop();
        SetState(PlayerState.Stopped);
    }

    public void Seek(TimeSpan position) => _engine.Seek(position);

    public TimeSpan Position => _engine.Position;
    public TimeSpan Duration => _engine.Duration;

    private float _volume = 1f;
    public float Volume
    {
        get => _volume;
        set { _volume = value; _engine.Volume = value; }
    }

    public void SetShuffle(bool on) => Queue.SetShuffle(on);
    public RepeatMode Repeat
    {
        get => Queue.Repeat;
        set { Queue.Repeat = value; _engine.PrepareNext(); }
    }

    private void SetState(PlayerState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _engine.Dispose();
}
