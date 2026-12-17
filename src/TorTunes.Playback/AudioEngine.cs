using ManagedBass;
using ManagedBass.Mix;
using ManagedBass.Wasapi;
using TorTunes.Core.Models;

namespace TorTunes.Playback;

public enum OutputMode
{
    /// <summary>Normal Windows output, mixed with other apps.</summary>
    Shared,
    /// <summary>WASAPI exclusive: the app owns the device and plays at each track's own sample rate.</summary>
    Exclusive,
    /// <summary>No device: the caller pulls audio with <see cref="AudioEngine.ReadDecoded"/>. Used by tests.</summary>
    Decode,
}

/// <summary>A playback failure. <see cref="IsOutputError"/> means the audio device, not the file, is the problem.</summary>
public sealed class PlaybackException(string message, bool isOutputError = false) : Exception(message)
{
    public bool IsOutputError { get; } = isOutputError;
}

/// <summary>
/// BASS-based player with sample-exact gapless playback.
///
/// Every track is decoded and (only if needed) resampled to the output rate. One continuous output stream
/// is filled by <see cref="Fill"/>: when the current track runs out in the middle of a buffer, the rest of that
/// buffer is filled from the already-opened next track, so consecutive tracks join with no gap and no overlap.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private const int Channels = 2;
    private const int FrameBytes = Channels * sizeof(float);

    /// <summary>Audio rendered ahead of what is heard (shared output). Long enough that a busy computer cannot starve it.</summary>
    private const float OutputBufferSeconds = 0.8f;

    /// <summary>Per file, read ahead from disk by BASS on its own thread (about 6 s of a 24/192 FLAC).</summary>
    private const int FileReadAheadBytes = 8 << 20;

    private static readonly Lock InitLock = new();
    private static bool _pluginsLoaded;
    private static int _sharedDevice; // the BASS device shared output uses ("Default"), once initialized
    private long _generation;         // bumped whenever the timeline restarts, so a stale output position is ignored

    private readonly OutputMode _mode;
    private readonly Lock _lock = new();         // guards the slot state; held only briefly (the audio thread takes it)
    private readonly Lock _control = new();      // serializes Play/Seek/Stop
    private readonly StreamProcedure _streamProc;
    private readonly WasapiProcedure _wasapiProc;
    private readonly Timer _timer;

    private int _stream;          // the continuous output stream
    private int _rate;            // its sample rate
    private bool _wasapiInit;
    private long _framesProduced; // frames written by Fill since the last timeline reset

    private readonly List<Slot> _timeline = []; // tracks in the current timeline, in order
    private Slot? _current;   // being decoded now
    private Slot? _next;      // opened and waiting
    private Slot? _audible;   // being heard now
    private Track? _rateSwitchNext; // exclusive mode: next track needs the device reopened
    private bool _endedRaised;
    private readonly SyncProcedure _deviceFailProc;
    private readonly DeviceWatcher? _devices;
    private int _recovering;
    private bool _disposed;
    private float _volume = 1f;

    private sealed class Slot(int source, int resampler, Track track, int nativeRate, TimeSpan duration)
    {
        public int Source { get; } = source;
        public int Resampler { get; } = resampler;
        public Track Track { get; } = track;
        public int NativeRate { get; } = nativeRate;
        public TimeSpan Duration { get; } = duration;
        public long StartFrame { get; set; } = -1;
        public long EndFrame { get; set; } = -1;
        public TimeSpan StartOffset { get; set; }
    }

    /// <summary>Asked for the track that should follow the current one.</summary>
    public Func<Track?>? NextTrackProvider { get; set; }

    /// <summary>Raised (thread pool) when decoding moved on to the prepared next track, shortly before it is heard.</summary>
    public event Action<Track>? Advanced;

    /// <summary>Raised (thread pool) when a track becomes audible.</summary>
    public event Action<Track>? TrackStarted;

    /// <summary>Raised (thread pool) when the last track has finished playing.</summary>
    public event Action? Ended;

    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }
    public OutputMode Mode => _mode;
    public int OutputRate => _rate;
    public Track? CurrentTrack { get { lock (_lock) return _audible?.Track; } }

    public AudioEngine(OutputMode mode = OutputMode.Shared, int wasapiDevice = -1)
    {
        _mode = mode;
        WasapiDevice = wasapiDevice;
        _streamProc = Fill;
        _wasapiProc = OnWasapiData;

        lock (InitLock)
        {
            int device = mode == OutputMode.Shared ? -1 : 0; // 0 = "no sound": decoding only
            if (Bass.Init(device, 48000))
            {
                if (device == -1) _sharedDevice = Bass.CurrentDevice;
            }
            else if (Bass.LastError == Errors.Already && device == -1)
            {
                // Shared output was opened before (e.g. before switching to exclusive mode, which takes the device away
                // from it). BASS doesn't reconnect by itself, so close it and open it fresh.
                Bass.CurrentDevice = SharedDevice();
                Bass.Free();
                if (!Bass.Init(-1, 48000)) throw new PlaybackException($"Could not start audio output ({Bass.LastError}).");
                _sharedDevice = Bass.CurrentDevice;
                LoadPlugins();
            }
            else if (Bass.LastError != Errors.Already)
            {
                throw new PlaybackException($"Could not start audio output ({Bass.LastError}).");
            }
            Bass.AsyncFileBufferLength = FileReadAheadBytes;
            if (!_pluginsLoaded)
            {
                LoadPlugins();
                _pluginsLoaded = true;
            }
        }

        _deviceFailProc = (_, _, _, _) => ScheduleRecovery();
        CreateStream(mode == OutputMode.Shared ? DeviceRate() : 44100);
        _timer = new Timer(_ => Tick(), null, 100, 100);

        // Shared output follows Windows' default device (e.g. switching to a headset) instead of going silent.
        if (mode == OutputMode.Shared && OperatingSystem.IsWindows())
        {
            _devices = new DeviceWatcher();
            _devices.DefaultDeviceChanged += ScheduleRecovery;
        }
    }

    private static void LoadPlugins()
    {
        foreach (var plugin in new[] { "bassflac.dll", "bassopus.dll" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, plugin);
            if (File.Exists(path)) Bass.PluginLoad(path);
        }
    }

    /// <summary>Raised (thread pool) after playback moved to a new output device by itself.</summary>
    public event Action? OutputDeviceChanged;

    private void ScheduleRecovery()
    {
        if (_mode != OutputMode.Shared || _disposed) return;
        ThreadPool.QueueUserWorkItem(_ => RecoverOutput());
    }

    /// <summary>
    /// The output device changed or stopped working: reopen BASS on the current default device and carry on
    /// with the same track from the same place (paused stays paused).
    /// </summary>
    private void RecoverOutput()
    {
        if (Interlocked.Exchange(ref _recovering, 1) == 1) return;
        try
        {
            Track? track;
            TimeSpan position;
            bool playing, paused;
            lock (_control)
            {
                if (_disposed) return;
                track = CurrentTrack;
                position = Position;
                playing = IsPlaying;
                paused = IsPaused;
                StopOutput(reset: true);
                lock (_lock) ClearLocked();
                IsPlaying = false;
                IsPaused = false;
                lock (InitLock)
                {
                    Bass.Free();
                    _stream = 0;
                    if (!Bass.Init(-1, 48000)) return;
                    _sharedDevice = Bass.CurrentDevice;
                    LoadPlugins();
                }
                CreateStream(DeviceRate());
            }
            if (playing && track != null) Play(track, position, paused);
            Raise(() => OutputDeviceChanged?.Invoke());
        }
        catch (Exception)
        {
            // Nothing sensible to do from a background thread; the next Play will try again.
        }
        finally
        {
            Interlocked.Exchange(ref _recovering, 0);
        }
    }

    public int WasapiDevice { get; }

    private static int DeviceRate()
    {
        Bass.CurrentDevice = SharedDevice();
        return Bass.GetInfo(out var info) && info.SampleRate > 0 ? info.SampleRate : 48000;
    }

    /// <summary>
    /// The real output device for shared mode. BASS remembers a "current device" per thread, and the exclusive and
    /// test engines use device 0 ("no sound"), so shared output must always pick its device explicitly or it can end up
    /// playing silently.
    /// </summary>
    private static int SharedDevice()
    {
        if (_sharedDevice > 0) return _sharedDevice;
        for (int i = 1; Bass.GetDeviceInfo(i, out var d); i++)
            if (d.IsDefault && d.IsInitialized) return _sharedDevice = i;
        return 1;
    }

    private void CreateStream(int rate)
    {
        if (_stream != 0) Bass.StreamFree(_stream);
        Bass.CurrentDevice = _mode == OutputMode.Shared ? SharedDevice() : 0;
        var flags = BassFlags.Float;
        if (_mode != OutputMode.Shared) flags |= BassFlags.Decode;
        _stream = Bass.CreateStream(rate, Channels, flags, _streamProc);
        if (_stream == 0) throw new PlaybackException($"Could not create output stream ({Bass.LastError}).");
        _rate = rate;
        if (_mode == OutputMode.Shared)
        {
            Bass.ChannelSetAttribute(_stream, ChannelAttribute.Buffer, OutputBufferSeconds);
            Bass.ChannelSetAttribute(_stream, ChannelAttribute.Volume, _volume);
            Bass.ChannelSetSync(_stream, (SyncFlags)14 /* BASS_SYNC_DEV_FAIL */, 0, _deviceFailProc); // e.g. the device was unplugged
        }
    }

    // ================= public control =================

    /// <summary>Starts <paramref name="track"/> from <paramref name="startAt"/>, replacing whatever was playing.</summary>
    public void Play(Track track, TimeSpan startAt = default) => Play(track, startAt, paused: false);

    private void Play(Track track, TimeSpan startAt, bool paused)
    {
        lock (_control)
        {
            StopOutput(reset: true);
            lock (_lock) ClearLocked();

            if (_mode == OutputMode.Exclusive)
            {
                var native = ProbeRate(track);
                if (native > 0 && native != _rate) ReopenExclusive(native);
            }

            var slot = Open(track) ?? throw new PlaybackException($"Can't play \"{track.DisplayTitle}\" ({Bass.LastError}).");
            if (startAt > TimeSpan.Zero) SeekSlot(slot, startAt);

            lock (_lock)
            {
                slot.StartFrame = 0;
                Interlocked.Exchange(ref _framesProduced, 0);
                Interlocked.Increment(ref _generation);
                _timeline.Add(slot);
                _current = slot;
                _audible = slot;
                _endedRaised = false;
                IsPlaying = true;
                IsPaused = paused;
            }
            if (!paused) StartOutput(restart: true);
            else if (_mode == OutputMode.Shared) ResetSharedPosition();
        }
        PrepareNext();
        Raise(() => TrackStarted?.Invoke(track));
    }

    public void Pause()
    {
        lock (_control)
        {
            if (!IsPlaying || IsPaused) return;
            StopOutput(reset: false);
            IsPaused = true;
        }
    }

    public void Resume()
    {
        lock (_control)
        {
            if (!IsPlaying || !IsPaused) return;
            IsPaused = false;
            StartOutput(restart: false);
        }
    }

    public void Stop()
    {
        lock (_control)
        {
            StopOutput(reset: true);
            lock (_lock) ClearLocked();
            IsPlaying = false;
            IsPaused = false;
        }
    }

    public void Seek(TimeSpan position)
    {
        Slot? slot;
        lock (_control)
        {
            lock (_lock) slot = _audible;
            if (slot == null) return;
            StopOutput(reset: true);
            lock (_lock)
            {
                // Drop everything except the track being heard, and restart the timeline from it.
                foreach (var s in _timeline.Where(s => s != slot).ToList()) FreeLocked(s);
                if (_next != null) { FreeLocked(_next); _next = null; }
                _timeline.Clear();
                _timeline.Add(slot);
                _current = slot;
                _audible = slot;
                _rateSwitchNext = null;
                _endedRaised = false;
                Interlocked.Exchange(ref _framesProduced, 0);
                Interlocked.Increment(ref _generation);
                slot.StartFrame = 0;
                slot.EndFrame = -1;
            }
            SeekSlot(slot, position);
            if (IsPlaying && !IsPaused) StartOutput(restart: true);
            else if (_mode == OutputMode.Shared) ResetSharedPosition();
        }
        PrepareNext();
    }

    public TimeSpan Position
    {
        get
        {
            var generation = Interlocked.Read(ref _generation);
            var heard = OutputFrame(); // before taking _lock (see OutputFrame)
            lock (_lock)
            {
                var s = _audible;
                if (s == null) return TimeSpan.Zero;
                if (generation != _generation) return s.StartOffset; // timeline just restarted
                var frames = Math.Max(0, heard - s.StartFrame);
                if (s.EndFrame >= 0) frames = Math.Min(frames, s.EndFrame - s.StartFrame);
                var t = s.StartOffset + TimeSpan.FromSeconds(frames / (double)_rate);
                return t > s.Duration ? s.Duration : t;
            }
        }
    }

    public TimeSpan Duration { get { lock (_lock) return _audible?.Duration ?? TimeSpan.Zero; } }

    /// <summary>0..1</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_mode == OutputMode.Shared)
            {
                Bass.ChannelSetAttribute(_stream, ChannelAttribute.Volume, _volume);
            }
            else
            {
                List<Slot> slots;
                lock (_lock) slots = _timeline.Append(_next).OfType<Slot>().ToList();
                foreach (var s in slots) // outside _lock (see OutputFrame)
                    Bass.ChannelSetAttribute(s.Source, ChannelAttribute.Volume, _volume);
            }
        }
    }

    /// <summary>Re-asks <see cref="NextTrackProvider"/> what follows the current track. Call after the queue changes.</summary>
    public void PrepareNext()
    {
        Track? want;
        Slot? stale = null;
        // Ask the queue outside _lock: the audio thread needs _lock every few milliseconds, and the queue is the UI's.
        lock (_lock) { if (_current == null || !IsPlaying) return; }
        want = NextTrackProvider?.Invoke();
        lock (_lock)
        {
            if (_current == null || !IsPlaying) return;
            if (_next != null && want != null && ReferenceEquals(_next.Track, want)) return;
            stale = _next;
            _next = null;
            _rateSwitchNext = null;
        }
        if (stale != null) FreeSlot(stale); // outside _lock (see OutputFrame)
        if (want == null) return;

        if (_mode == OutputMode.Exclusive)
        {
            var native = ProbeRate(want);
            if (native > 0 && native != _rate)
            {
                lock (_lock) _rateSwitchNext = want; // can't be gapless: device must change rate
                return;
            }
        }

        // Open the file outside the lock so the audio thread is never kept waiting.
        var slot = Open(want);
        if (slot == null) return;
        bool used = false;
        var stillWanted = ReferenceEquals(NextTrackProvider?.Invoke(), want); // outside _lock, as above
        lock (_lock)
        {
            if (_next == null && _current != null && stillWanted)
            {
                _next = slot;
                used = true;
            }
        }
        if (!used) FreeSlot(slot);
    }

    /// <summary>Decode mode only: pulls interleaved stereo float samples. Returns the number of floats written.</summary>
    public int ReadDecoded(float[] buffer)
    {
        if (_mode != OutputMode.Decode) throw new InvalidOperationException("Only in Decode mode.");
        int got = Bass.ChannelGetData(_stream, buffer, (buffer.Length * sizeof(float)) | (int)DataFlags.Float);
        return got < 0 ? 0 : got / sizeof(float);
    }

    // ================= the audio thread =================

    /// <summary>Fills the output buffer from the current track, continuing into the next one at the exact sample it ends.</summary>
    private int Fill(int handle, IntPtr buffer, int length, IntPtr user)
    {
        int written = 0;
        Track? advancedTo = null;
        if (!_control.IsHeldByCurrentThread) AudioThread.Prioritize(); // not the first fill, done by Play on the UI thread
        lock (_lock)
        {
            while (written < length)
            {
                var cur = _current;
                if (cur == null) break;
                int got = Bass.ChannelGetData(cur.Resampler, buffer + written, length - written);
                if (got > 0)
                {
                    written += got;
                    continue;
                }
                // Current track finished exactly here.
                cur.EndFrame = _framesProduced + written / FrameBytes;
                var next = _next;
                _next = null;
                if (next != null)
                {
                    next.StartFrame = cur.EndFrame;
                    _timeline.Add(next);
                    _current = next;
                    advancedTo = next.Track;
                }
                else
                {
                    _current = null;
                }
            }
            if (written < length)
            {
                unsafe { new Span<byte>((byte*)buffer + written, length - written).Clear(); }
            }
            Interlocked.Add(ref _framesProduced, length / FrameBytes);
        }
        if (advancedTo != null)
        {
            var t = advancedTo;
            Raise(() => { Advanced?.Invoke(t); PrepareNext(); });
        }
        return length;
    }

    private int OnWasapiData(IntPtr buffer, int length, IntPtr user)
    {
        AudioThread.Prioritize();
        int got = Bass.ChannelGetData(_stream, buffer, length);
        return got < 0 ? 0 : got;
    }

    /// <summary>Every 100 ms: notice which track is audible, and when everything has finished.</summary>
    private void Tick()
    {
        Track? started = null;
        bool ended = false;
        Track? rateSwitch = null;
        if (!IsPlaying) return;
        var generation = Interlocked.Read(ref _generation);
        var heard = OutputFrame(); // before taking _lock (see OutputFrame)
        var finished = new List<Slot>();
        lock (_lock)
        {
            if (!IsPlaying || _timeline.Count == 0 || generation != _generation) return;
            var nowAudible = _timeline.LastOrDefault(s => s.StartFrame >= 0 && s.StartFrame <= heard) ?? _timeline[0];
            if (!ReferenceEquals(nowAudible, _audible))
            {
                _audible = nowAudible;
                started = nowAudible.Track;
                // Tracks that have been fully heard: take them off the timeline now, free them after the lock.
                foreach (var old in _timeline.TakeWhile(s => s != nowAudible).ToList())
                {
                    _timeline.Remove(old);
                    finished.Add(old);
                }
            }
            var last = _timeline[^1];
            if (_current == null && _next == null && last.EndFrame >= 0 && heard >= last.EndFrame && !_endedRaised)
            {
                _endedRaised = true;
                rateSwitch = _rateSwitchNext;
                _rateSwitchNext = null;
                if (rateSwitch == null) { ended = true; IsPlaying = false; }
            }
        }
        foreach (var old in finished) FreeSlot(old);
        if (started != null) TrackStarted?.Invoke(started);
        if (rateSwitch != null)
        {
            Advanced?.Invoke(rateSwitch);
            try { Play(rateSwitch); } catch (PlaybackException) { Ended?.Invoke(); }
        }
        else if (ended)
        {
            Ended?.Invoke();
        }
    }

    // ================= helpers =================

    /// <summary>
    /// Frames the listener has heard so far on the current timeline. Must be called WITHOUT holding _lock: the audio
    /// thread holds BASS's own lock while it waits for _lock in Fill, so asking BASS for positions while holding _lock
    /// can deadlock (the app freezes).
    /// </summary>
    private long OutputFrame()
    {
        switch (_mode)
        {
            case OutputMode.Shared:
                var pos = Bass.ChannelGetPosition(_stream, PositionFlags.Bytes);
                return pos < 0 ? 0 : pos / FrameBytes;
            case OutputMode.Exclusive:
                var buffered = _wasapiInit ? BassWasapi.GetData(IntPtr.Zero, (int)DataFlags.Available) : 0;
                return Math.Max(0, Interlocked.Read(ref _framesProduced) - Math.Max(0, buffered) / FrameBytes);
            default:
                return Interlocked.Read(ref _framesProduced);
        }
    }

    private Slot? Open(Track track)
    {
        int src = Bass.CreateStream(track.Path, 0, 0, BassFlags.Decode | BassFlags.Float | BassFlags.Prescan | BassFlags.AsyncFile | BassFlags.Unicode); // AsyncFile: the disk is read by its own thread, never by the audio thread
        if (src == 0) return null;
        var info = Bass.ChannelGetInfo(src);
        var len = Bass.ChannelGetLength(src, PositionFlags.Bytes);
        var duration = len > 0 ? TimeSpan.FromSeconds(Bass.ChannelBytes2Seconds(src, len)) : TimeSpan.Zero;

        // A small per-track mixer converts to the output rate and channel layout (bit-exact when they already match).
        int mix = BassMix.CreateMixerStream(_rate, Channels, BassFlags.Decode | BassFlags.Float | BassFlags.MixerEnd);
        if (mix == 0 || !BassMix.MixerAddChannel(mix, src, BassFlags.MixerChanNoRampin | BassFlags.MixerChanDownMix))
        {
            Bass.StreamFree(src);
            if (mix != 0) Bass.StreamFree(mix);
            return null;
        }
        Bass.ChannelSetAttribute(src, ChannelAttribute.SampleRateConversion, 4); // best-quality resampler
        if (_mode != OutputMode.Shared) Bass.ChannelSetAttribute(src, ChannelAttribute.Volume, _volume);
        return new Slot(src, mix, track, info.Frequency, duration);
    }

    private static int ProbeRate(Track track)
    {
        if (track.SampleRate > 0) return track.SampleRate;
        int h = Bass.CreateStream(track.Path, 0, 0, BassFlags.Decode | BassFlags.Unicode);
        if (h == 0) return 0;
        var rate = Bass.ChannelGetInfo(h).Frequency;
        Bass.StreamFree(h);
        return rate;
    }

    private static void SeekSlot(Slot slot, TimeSpan position)
    {
        var target = position < TimeSpan.Zero ? TimeSpan.Zero : position > slot.Duration ? slot.Duration : position;
        var bytes = Bass.ChannelSeconds2Bytes(slot.Source, target.TotalSeconds);
        BassMix.ChannelSetPosition(slot.Source, bytes, PositionFlags.Bytes | PositionFlags.MixerReset);
        slot.StartOffset = target;
    }

    private void StartOutput(bool restart)
    {
        switch (_mode)
        {
            case OutputMode.Shared:
                Bass.ChannelPlay(_stream, restart);
                break;
            case OutputMode.Exclusive:
                if (!_wasapiInit && !InitWasapi(_rate))
                    throw new PlaybackException($"Exclusive mode is not available on this device ({Bass.LastError}). Switch back to shared output in Settings.", isOutputError: true);
                BassWasapi.Start();
                break;
        }
    }

    private void StopOutput(bool reset)
    {
        switch (_mode)
        {
            case OutputMode.Shared:
                if (reset) Bass.ChannelStop(_stream);
                else Bass.ChannelPause(_stream);
                break;
            case OutputMode.Exclusive:
                if (_wasapiInit) BassWasapi.Stop(reset);
                break;
        }
    }

    private void ResetSharedPosition()
    {
        // Paused seek: restart the stream (clears its buffer and resets its position) and pause right away.
        Bass.ChannelPlay(_stream, true);
        Bass.ChannelPause(_stream);
    }

    private bool InitWasapi(int rate)
    {
        _wasapiInit = BassWasapi.Init(WasapiDevice, rate, Channels, WasapiInitFlags.Exclusive | WasapiInitFlags.EventDriven, 0.1f, 0, _wasapiProc);
        return _wasapiInit;
    }

    private void ReopenExclusive(int rate)
    {
        if (_wasapiInit)
        {
            BassWasapi.Stop(true);
            BassWasapi.Free();
            _wasapiInit = false;
        }
        CreateStream(rate);
        if (InitWasapi(rate)) return;

        // Device can't do this rate exclusively: use its preferred rate and resample.
        if (!BassWasapi.Init(WasapiDevice, 0, Channels, WasapiInitFlags.Exclusive | WasapiInitFlags.AutoFormat | WasapiInitFlags.EventDriven, 0.1f, 0, _wasapiProc))
            throw new PlaybackException($"Exclusive mode is not available on this device ({Bass.LastError}). Switch back to shared output in Settings.", isOutputError: true);
        _wasapiInit = true;
        CreateStream(BassWasapi.Info.Frequency);
    }

    private void ClearLocked()
    {
        foreach (var s in _timeline) FreeSlot(s);
        _timeline.Clear();
        if (_next != null) FreeSlot(_next);
        _current = _next = _audible = null;
        _rateSwitchNext = null;
        Interlocked.Exchange(ref _framesProduced, 0);
        Interlocked.Increment(ref _generation);
    }

    private void FreeLocked(Slot s)
    {
        FreeSlot(s);
        _timeline.Remove(s);
    }

    private static void FreeSlot(Slot s)
    {
        Bass.StreamFree(s.Resampler);
        Bass.StreamFree(s.Source);
    }

    private static void Raise(Action a) => ThreadPool.QueueUserWorkItem(_ => a());

    public void Dispose()
    {
        _disposed = true;
        if (OperatingSystem.IsWindows()) _devices?.Dispose();
        _timer.Dispose();
        lock (_control)
        {
            StopOutput(reset: true);
            lock (_lock) ClearLocked();
            if (_wasapiInit) { BassWasapi.Free(); _wasapiInit = false; }
            if (_stream != 0) Bass.StreamFree(_stream);
            _stream = 0;
        }
    }

    /// <summary>WASAPI output devices (index, name) for the exclusive-mode setting.</summary>
    public static IReadOnlyList<(int Index, string Name, bool IsDefault)> OutputDevices()
    {
        var list = new List<(int, string, bool)>();
        for (int i = 0; BassWasapi.GetDeviceInfo(i, out var d); i++)
            if (d.IsEnabled && !d.IsInput && !d.IsLoopback) list.Add((i, d.Name, d.IsDefault));
        return list;
    }
}
