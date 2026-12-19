using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TorTunes.Core.Models;
using TorTunes.Playback;

namespace TorTunes.Shared;

/// <summary>UI-facing wrapper around the playback controller. All properties change on the UI thread.</summary>
public partial class PlayerService : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly LibraryService _library;
    private readonly IUiTimer _timer;
    private bool _suppressQueueSync;
    /// <summary>Reports each song start (Recently Played) and when it counts as played (Most Played).</summary>
    private readonly PlayCounter _plays = new();

    public PlaybackController Controller { get; }

    [ObservableProperty] public partial Track? CurrentTrack { get; set; }
    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial double Duration { get; set; } = 1;
    [ObservableProperty] public partial string PositionText { get; set; } = "";
    [ObservableProperty] public partial string RemainingText { get; set; } = "";
    [ObservableProperty] public partial bool IsShuffle { get; set; }
    [ObservableProperty] public partial RepeatMode Repeat { get; set; }
    [ObservableProperty] public partial string? LastError { get; set; }

    /// <summary>True while the user drags the seek slider (stops the timer from fighting them).</summary>
    public bool IsSeeking { get; set; }

    /// <summary>Tracks after the current one, for the Up Next list.</summary>
    public ObservableCollection<Track> UpNext { get; } = [];

    /// <summary>Asks the interface where playback was started from (its current page); null if it can't tell.</summary>
    public Func<PlaySource?>? SourceProvider { get; set; }

    public PlayerService(IUiDispatcher ui, LibraryService library, OutputMode mode, int wasapiDevice = -1)
    {
        _ui = ui;
        _library = library;
        try
        {
            Controller = new PlaybackController(mode, wasapiDevice);
        }
        catch (PlaybackException) when (mode == OutputMode.Exclusive)
        {
            Controller = new PlaybackController(OutputMode.Shared);
        }

        Controller.TrackChanged += (_, _) => _ui.TryEnqueue(OnTrackChanged);
        Controller.StateChanged += (_, _) => _ui.TryEnqueue(() =>
        {
            IsPlaying = Controller.State == PlayerState.Playing;
            _plays.SetPlaying(IsPlaying, DateTime.UtcNow);
        });
        _plays.Started += (t, at) => _library.PlayStarted(t.Id, at);
        _plays.Counted += (t, _) => _library.PlayCounted(t.Id);
        Controller.Error += (_, msg) => _ui.TryEnqueue(() => LastError = msg);
        Controller.Queue.Changed += (_, _) => _ui.TryEnqueue(SyncUpNext);

        _timer = ui.CreateTimer(TimeSpan.FromMilliseconds(250), () =>
        {
            UpdatePosition();
            _plays.Update(DateTime.UtcNow);
        });
        _timer.Start();
    }

    public float Volume
    {
        get => Controller.Volume;
        set
        {
            if (Math.Abs(Controller.Volume - value) < 0.0001) return;
            Controller.Volume = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Changes shared/exclusive output on the fly; keeps playing where it was.</summary>
    public bool SetOutput(OutputMode mode, int device)
    {
        try
        {
            Controller.SetOutputMode(mode, device);
            return true;
        }
        catch (PlaybackException ex)
        {
            LastError = ex.Message;
            Controller.SetOutputMode(OutputMode.Shared);
            return false;
        }
    }

    // ---------- commands ----------

    /// <summary>The page the current list was started from (for "go to the playing song" in the player bar).</summary>
    public PlaySource? Source { get; private set; }

    public void PlayTracks(IReadOnlyList<Track> tracks, int startIndex = 0)
    {
        Source = SourceProvider?.Invoke();
        if (IsShuffle) Controller.SetShuffle(false);
        Controller.PlayTracks(tracks, startIndex);
        if (IsShuffle) Controller.SetShuffle(true);
    }

    public void PlayNext(IEnumerable<Track> tracks)
    {
        if (Controller.Queue.Current == null) { PlayTracks(tracks.ToList()); return; }
        Controller.Queue.PlayNext(tracks);
    }

    public void AddToQueue(IEnumerable<Track> tracks)
    {
        if (Controller.Queue.Current == null) { PlayTracks(tracks.ToList()); return; }
        Controller.Queue.Add(tracks);
    }

    [RelayCommand] private void PlayPause() => Controller.TogglePlayPause();
    [RelayCommand] private void Next() => Controller.Next();
    [RelayCommand] private void Previous() => Controller.Previous();

    [RelayCommand]
    private void ToggleShuffle()
    {
        IsShuffle = !IsShuffle;
        Controller.SetShuffle(IsShuffle);
    }

    [RelayCommand]
    private void CycleRepeat()
    {
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        Controller.Repeat = Repeat;
    }

    public void SeekTo(double seconds)
    {
        Controller.Seek(TimeSpan.FromSeconds(seconds));
        Position = seconds;
    }

    public void PlayUpNextItem(Track t)
    {
        var idx = Controller.Queue.Items.ToList().FindIndex(Controller.Queue.Index + 1, x => ReferenceEquals(x, t));
        if (idx >= 0) Controller.PlayQueueIndex(idx);
    }

    public void RemoveFromUpNext(Track t)
    {
        var idx = Controller.Queue.Items.ToList().FindIndex(Controller.Queue.Index + 1, x => ReferenceEquals(x, t));
        if (idx >= 0) Controller.Queue.RemoveAt(idx);
    }

    /// <summary>Called after the user drag-reordered the Up Next list.</summary>
    public void CommitUpNextOrder()
    {
        _suppressQueueSync = true;
        try { Controller.Queue.ReplaceUpNext(UpNext.ToList()); }
        finally { _suppressQueueSync = false; }
    }

    public void ClearUpNext() => Controller.Queue.ReplaceUpNext([]);

    /// <summary>After a tag edit or rescan, swap in the fresh track objects.</summary>
    /// <summary>Songs about to be deleted: stops playback if one is playing and takes them out of the queue.</summary>
    public void Forget(IReadOnlySet<long> trackIds)
    {
        var q = Controller.Queue;
        if (q.Current is { } current && trackIds.Contains(current.Id)) Controller.Stop();
        for (int i = q.Items.Count - 1; i >= 0; i--)
            if (trackIds.Contains(q.Items[i].Id)) q.RemoveAt(i);
    }

    public void RefreshTracks(IReadOnlyList<Track> all)
    {
        var byId = all.ToDictionary(t => t.Id);
        Controller.Queue.UpdateTracks(byId);
        if (CurrentTrack != null && byId.TryGetValue(CurrentTrack.Id, out var fresh) && !ReferenceEquals(fresh, CurrentTrack))
        {
            bool coverChanged = fresh.CoverHash != CurrentTrack.CoverHash;
            CurrentTrack = fresh;
            if (coverChanged) _ = LoadCoverAsync(fresh);
        }
    }

    // ---------- internals ----------

    private void OnTrackChanged()
    {
        var t = Controller.CurrentTrack;
        Core.Breadcrumbs.Note($"now playing: {t?.Path}");
        _plays.TrackStarted(t, DateTime.UtcNow, Controller.State == PlayerState.Playing);
        if (t != null && _library.AllTracks.FirstOrDefault(x => x.Id == t.Id) is { } fresh) t = fresh;
        CurrentTrack = t;
        Duration = Math.Max(1, Controller.Duration.TotalSeconds);
        UpdatePosition();
        _ = LoadCoverAsync(t);
        SyncUpNext();
    }

    private Task LoadCoverAsync(Track? t) => OnCoverNeeded(t);

    /// <summary>The song's cover picture is needed (or cleared, if null). Each interface loads it in its own picture type.</summary>
    protected virtual Task OnCoverNeeded(Track? track) => Task.CompletedTask;

    private void SyncUpNext()
    {
        if (_suppressQueueSync) return;
        var items = Controller.Queue.UpNext.ToList();
        if (items.Count == UpNext.Count && items.Zip(UpNext).All(p => ReferenceEquals(p.First, p.Second))) return;
        UpNext.Clear();
        foreach (var t in items) UpNext.Add(t);
    }

    private void UpdatePosition()
    {
        if (Controller.State == PlayerState.Stopped && Controller.CurrentTrack == null) return;
        var d = Controller.Duration.TotalSeconds;
        if (d > 0) Duration = d;
        var p = Controller.Position.TotalSeconds;
        if (!IsSeeking) Position = p;
        PositionText = Format.Time(TimeSpan.FromSeconds(p));
        RemainingText = "-" + Format.Time(TimeSpan.FromSeconds(Math.Max(0, Duration - p)));
    }

    public virtual void Dispose()
    {
        _timer.Stop();
        Controller.Dispose();
    }
}
