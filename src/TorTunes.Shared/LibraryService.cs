using CommunityToolkit.Mvvm.ComponentModel;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>
/// App-wide access to the library: the DB, scanning, the watcher, and an in-memory snapshot of all tracks
/// that every view reads from. Raises <see cref="Changed"/> on the UI thread whenever the library changes.
/// </summary>
public sealed partial class LibraryService : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private CancellationTokenSource? _scanCts;

    public LibraryDb Db { get; }
    public RootRepository Roots { get; }
    public TrackRepository Tracks { get; }
    public LibraryScanner Scanner { get; }
    public Core.Tags.TagEditService Tags { get; }
    public PlaylistRepository Playlists { get; }
    public PlayHistoryRepository History { get; }
    /// <summary>Songs deleted from the library with their files kept (scans skip them).</summary>
    public RemovedPathsRepository Removed { get; }

    /// <summary>Playlists, favorites, ids and history kept on the library disk (off until the user turns it on).</summary>
    public Core.Home.HomeCoordinator Home { get; }

    /// <summary>Raised on the UI thread when the library disk brought in changes (refresh playlists, hearts, history).</summary>
    public event EventHandler? HomeChanged;

    [ObservableProperty] public partial string HomeStatus { get; set; } = "";

    private CancellationTokenSource? _homeDebounce;
    private bool _pulling; // true while screens refresh after changes came in from the disk (UI thread only)

    /// <summary>Something that lives on the library disk changed here: save it there shortly (changes arrive in bursts).</summary>
    public void RequestHomeSync()
    {
        if (!Home.Enabled) return;
        _homeDebounce?.Cancel();
        var cts = _homeDebounce = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(4), cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) _ = SyncHomeAsync();
        }, TaskScheduler.Default);
    }

    public async Task SyncHomeAsync()
    {
        if (!Home.Enabled) { HomeStatus = ""; return; }
        try
        {
            var r = await Task.Run(Home.SyncAll);
            _ui.TryEnqueue(() => HomeStatus = r.Message);
            if (r.ChangedLocal)
            {
                await ReloadAsync();
                // Refreshing the screens after a pull must not queue another save to the disk (that was a loop).
                _ui.TryEnqueue(() =>
                {
                    _pulling = true;
                    try { HomeChanged?.Invoke(this, EventArgs.Empty); }
                    finally { _pulling = false; }
                });
            }
        }
        catch (Exception ex) { ErrorLog.Log(ex); }
    }
    /// <summary>Raised on the UI thread after a play is recorded (Recently Played / Most Played refresh).</summary>
    public event EventHandler? PlaysChanged;

    // Play history is written in the background, one step at a time and in order, so "counted" always lands
    // on the play that "started" just created.
    private readonly object _historyLock = new();
    private Task _historyQueue = Task.CompletedTask;
    private long _currentPlayId;

    /// <summary>A song started playing: it goes to the top of Recently Played.</summary>
    public void PlayStarted(long trackId, DateTime startedUtc) =>
        EnqueueHistory(() => _currentPlayId = History.RecordStart(trackId, startedUtc));

    /// <summary>The song that started last was listened to long enough to count for Most Played.</summary>
    public void PlayCounted(long trackId) => EnqueueHistory(() =>
    {
        if (_currentPlayId != 0) History.MarkCounted(_currentPlayId, trackId);
    });

    private void EnqueueHistory(Action write)
    {
        lock (_historyLock)
            _historyQueue = _historyQueue.ContinueWith(_ =>
            {
                try { write(); }
                catch (Exception ex) { ErrorLog.Log(ex); }
                _ui.TryEnqueue(() => PlaysChanged?.Invoke(this, EventArgs.Empty));
            }, TaskScheduler.Default);
    }

    /// <summary>Current snapshot of all tracks. Replaced (never mutated) on every change.</summary>
    public IReadOnlyList<Track> AllTracks { get; private set; } = [];

    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";

    public event EventHandler? Changed;

    /// <summary>The library that is open (its file, music folder and this computer's database). Null for a bare database (tests, CLI).</summary>
    public Core.Home.LibraryLocation? Location { get; }

    /// <summary>A bare database with no library file (tests, the CLI). The app uses the other constructor.</summary>
    public LibraryService(IUiDispatcher ui) : this(ui, null) { }

    /// <summary>Opens the library at <paramref name="location"/>: this computer's database for it, with its one folder pointed at where the library file is now.</summary>
    public LibraryService(IUiDispatcher ui, Core.Home.LibraryLocation? location)
    {
        _ui = ui;
        Location = location;
        Db = new LibraryDb(location?.DbPath ?? LibraryDb.DefaultPath);
        Roots = new RootRepository(Db);
        Tracks = new TrackRepository(Db);
        Scanner = new LibraryScanner(Db);
        Tags = new Core.Tags.TagEditService(Scanner);
        Playlists = new PlaylistRepository(Db);
        History = new PlayHistoryRepository(Db);
        Removed = new RemovedPathsRepository(Db);
        Home = new Core.Home.HomeCoordinator(Db) { Enabled = location != null };
        // The library file's folder is the library's folder, wherever it is now (another drive letter, a backup disk, a network share).
        if (location != null && Roots.SetLibraryFolder(location.Folder) == null)
            HomeStatus = "This library's database has other folders; the library file's folder isn't one of them.";
        Playlists.Changed += (_, _) => { if (!_pulling) RequestHomeSync(); };
        PlaysChanged += (_, _) => RequestHomeSync();
        Scanner.LibraryChanged += (_, _) => _ = ReloadAsync();
    }

    public async Task StartAsync()
    {
        await Task.Run(Home.Prepare); // the disk's ids first, so new songs get them
        await ReloadAsync();
        await RescanAsync();
        await SyncHomeAsync();
    }

    public async Task ReloadAsync()
    {
        var all = await Task.Run(() => Tracks.GetAll());
        _ui.TryEnqueue(() =>
        {
            AllTracks = all;
            UpdateStatus();
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    public Task RescanAsync(bool force = false)
    {
        // Always on the interface thread, so progress and "finished" arrive in order (the Mac helper calls from other threads).
        if (_ui.HasThreadAccess) return ScanNowAsync(force);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () => { try { await ScanNowAsync(force); done.SetResult(); } catch (Exception ex) { done.SetException(ex); } }))
            done.SetResult(); // shutting down
        return done.Task;
    }

    private async Task ScanNowAsync(bool force)
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        IsScanning = true;
        Core.Breadcrumbs.Note(force ? "scan starts (full)" : "scan starts");
        var progress = new Progress<ScanProgress>(p =>
        {
            if (p.Total > 0) Status = $"Scanning… {p.Processed:N0} of {p.Total:N0}";
        });
        try
        {
            var r = await Scanner.ScanAllAsync(progress, cts.Token, force);
            await ReloadAsync();
            Core.Breadcrumbs.Note($"scan ended, {r.Errors.Count} unreadable files");
            if (r.Errors.Count > 0) Status = $"{AllTracks.Count:N0} songs · {r.Errors.Count} files could not be read";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_scanCts == cts) IsScanning = false;
        }
    }

    public void CancelScan() => _scanCts?.Cancel();

    public LibraryRoot AddRoot(string path)
    {
        var root = Roots.Add(path);
        _ = RescanAsync();
        return root;
    }

    /// <summary>Adds a library folder and waits until its songs are scanned in (used by Import).</summary>
    public async Task<LibraryRoot> AddRootAndScanAsync(string path, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var root = Roots.Add(path);
        await Scanner.ScanRootAsync(root, progress, ct);
        await ReloadAsync();
        return root;
    }

    /// <summary>Reads new or moved files into the library right away (instead of waiting for the folder watcher).</summary>
    public Task RefreshFilesAsync(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        return Task.Run(() => Scanner.RefreshFiles(list));
    }

    public void RemoveRoot(long id)
    {
        Roots.Remove(id);
        _ = ReloadAsync();
    }

    private void UpdateStatus()
    {
        if (IsScanning) return;
        var totalMs = AllTracks.Sum(t => t.DurationMs);
        var size = AllTracks.Sum(t => t.Size);
        var span = TimeSpan.FromMilliseconds(totalMs);
        Status = AllTracks.Count == 0 ? "" : $"{AllTracks.Count:N0} songs · {(span.TotalDays >= 1 ? $"{span.TotalDays:0.0} days" : $"{span.TotalHours:0.0} hours")} · {Format.Bytes(size)}";
    }

    public void Dispose()
    {
        _scanCts?.Cancel();
        _homeDebounce?.Cancel();
        try { if (Home.Enabled) Home.SyncAll(); } catch (Exception ex) { ErrorLog.Log(ex); } // last save on the way out
    }
}
