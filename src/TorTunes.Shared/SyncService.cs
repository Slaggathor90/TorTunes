using CommunityToolkit.Mvvm.ComponentModel;
using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.Shared;

/// <summary>Presets, which destinations are connected, planning and running syncs, for the UI.</summary>
public sealed partial class SyncService : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly LibraryService _library;
    private readonly IUiTimer _poll;
    private readonly Dictionary<string, bool> _connected = [];
    private Dictionary<string, HashSet<long>>? _includedCache;

    public SyncStore Store { get; }
    public PlaylistRepository Playlists { get; }

    /// <summary>Preset currently syncing (one at a time), or null.</summary>
    [ObservableProperty] public partial string? SyncingPresetId { get; set; }

    public event EventHandler? PresetsChanged;
    /// <summary>A destination was plugged in or removed.</summary>
    public event EventHandler? ConnectionChanged;

    /// <summary>Where finish messages go. Set by the interface once it has a window to show them in.</summary>
    public IAppNotices? Notices { get; set; }

    public SyncService(IUiDispatcher ui, LibraryService library)
    {
        _ui = ui;
        _library = library;
        Store = new SyncStore(library.Db);
        library.Home.ExtraDomains = () => [new PresetsDomain(Store)];
        library.HomeChanged += (_, _) => Store.RaisePresetsChanged();
        Store.PresetsChanged += (_, _) => library.RequestHomeSync();
        Playlists = library.Playlists;
        Store.PresetsChanged += (_, _) => _ui.TryEnqueue(() => { _includedCache = null; PresetsChanged?.Invoke(this, EventArgs.Empty); });
        Playlists.Changed += (_, _) => _includedCache = null;
        _library.Changed += (_, _) => _includedCache = null;
        // A library folder moved to a new drive letter: synced songs follow it, so they aren't copied again.
        _library.Scanner.RootsMoved += (_, moves) =>
        {
            foreach (var m in moves) Store.RemapMasters(m.OldPath, m.NewPath);
        };

        _poll = ui.CreateTimer(TimeSpan.FromSeconds(3), () => _ = PollSafeAsync());
        _poll.Start();
        _ = PollSafeAsync();
    }

    public IReadOnlyList<Preset> Presets => Store.GetPresets();

    public bool IsConnected(Preset p) => _connected.TryGetValue(p.Id, out var c) && c;

    private async Task PollSafeAsync()
    {
        try { await PollAsync(); }
        catch (Exception ex) { ErrorLog.Log(ex); }
    }

    private async Task PollAsync()
    {
        var presets = Store.GetPresets();
        var states = await Task.Run(() => presets.ToDictionary(p => p.Id, p => VolumeInfo.Resolve(p.Destination) != null));
        bool changed = states.Count != _connected.Count || states.Any(kv => !_connected.TryGetValue(kv.Key, out var old) || old != kv.Value);
        if (!changed) return;
        _connected.Clear();
        foreach (var kv in states) _connected[kv.Key] = kv.Value;
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Save(Preset p) => Store.SavePreset(p);

    public void Delete(Preset p) => Store.DeletePreset(p.Id);

    private IReadOnlyList<Track> PlaylistTracks(long id, IReadOnlyDictionary<long, Track> byId) => Playlists.GetTracks(id, byId);

    /// <summary>Builds the plan in the background. Null if the destination isn't connected.</summary>
    public Task<SyncPlan?> PlanAsync(Preset preset, DestinationSnapshot? snapshot = null) => Task.Run(() =>
    {
        var root = VolumeInfo.Resolve(preset.Destination);
        if (root == null) return null;
        var library = _library.AllTracks;
        var byId = library.ToDictionary(t => t.Id);
        var target = SyncPlanner.TargetDir(root, preset);
        var manifest = ManifestFile.LoadForSync(Store, preset, target, library);
        var all = Playlists.GetAll();
        var names = all.ToDictionary(p => p.Id, p => p.Name);
        var uids = all.ToDictionary(p => p.Id, p => p.Uid);
        return (SyncPlan?)SyncPlanner.Plan(preset, root, library, id => PlaylistTracks(id, byId), manifest, snapshot: snapshot,
            playlistName: id => names.GetValueOrDefault(id), favorites: new FavoritesRepository(Store.Db).GetAll(),
            playlistUid: id => uids.GetValueOrDefault(id));
    });

    /// <summary>
    /// What the next sync would do, worked out without the card: it assumes the card still holds what the manifest says
    /// it held at the last sync. Reads nothing from the destination.
    /// </summary>
    public Task<SyncPlan> PlanOfflineAsync(Preset preset) => Task.Run(() =>
    {
        var library = _library.AllTracks;
        var byId = library.ToDictionary(t => t.Id);
        var manifest = Store.GetManifest(preset.Id);
        var all = Playlists.GetAll();
        var names = all.ToDictionary(p => p.Id, p => p.Name);
        var uids = all.ToDictionary(p => p.Id, p => p.Uid);
        // The root is only used to build paths and is never touched.
        return SyncPlanner.Plan(preset, Path.Combine(Path.GetTempPath(), "tortunes-offline-plan"), library, id => PlaylistTracks(id, byId), manifest,
            storage: new NoStorage(), snapshot: DestinationSnapshot.FromManifest(manifest), playlistName: id => names.GetValueOrDefault(id),
            playlistUid: id => uids.GetValueOrDefault(id), offline: true);
    });

    private sealed class NoStorage : IStorageInfo
    {
        public (long Free, long Total) Get(string path) => (0, 0);
    }

    public Task<DestinationSnapshot?> SnapshotAsync(Preset preset) => Task.Run(() =>
    {
        var root = VolumeInfo.Resolve(preset.Destination);
        return root == null ? null : DestinationSnapshot.Take(SyncPlanner.TargetDir(root, preset));
    });

    /// <summary>The tracks a preset currently selects (for the "included in presets" menu).</summary>
    public HashSet<long> Included(Preset p)
    {
        _includedCache ??= [];
        if (_includedCache.TryGetValue(p.Id, out var set)) return set;
        var library = _library.AllTracks;
        var byId = library.ToDictionary(t => t.Id);
        set = SelectionResolver.Resolve(p.Selection, library, id => PlaylistTracks(id, byId)).Select(t => t.Id).ToHashSet();
        _includedCache[p.Id] = set;
        return set;
    }

    public IReadOnlyList<Preset> PresetsIncluding(IReadOnlyList<Track> tracks) =>
        Presets.Where(p => { var inc = Included(p); return tracks.Any(t => inc.Contains(t.Id)); }).ToList();

    /// <summary>The running sync, or the last one until it's dismissed. Shown by the device page whenever you're on it.</summary>
    [ObservableProperty] public partial SyncSession? Session { get; set; }

    /// <summary>Raised on the UI thread when a sync finishes (completed, stopped or failed).</summary>
    public event EventHandler<SyncSession>? SyncFinished;

    /// <summary>
    /// Starts a sync in the background and returns right away. Progress, the Stop button and the result live in the
    /// returned session, so they survive navigating away from the device page. Must be called on the UI thread.
    /// </summary>
    public SyncSession Start(SyncPlan plan)
    {
        if (SyncingPresetId != null) throw new InvalidOperationException("A sync is already running.");
        var session = new SyncSession(plan.Preset.Id, plan.Preset.Name);
        Session = session;
        SyncingPresetId = plan.Preset.Id;
        var progress = new Progress<SyncProgress>(session.Report); // created on the UI thread, so reports arrive there
        _ = RunAsync(plan, session, progress);
        return session;
    }

    private async Task RunAsync(SyncPlan plan, SyncSession session, IProgress<SyncProgress> progress)
    {
        SyncResult? result = null;
        string? error = null;
        try
        {
            var ffmpeg = FfmpegLocator.Find();
            if (ffmpeg == null && plan.Items.Any(i => i.NeedsConversion))
                throw new FileNotFoundException(OperatingSystem.IsWindows()
                    ? "ffmpeg.exe is needed to convert files. Install it with: winget install Gyan.FFmpeg"
                    : "ffmpeg is needed to convert files. Open Settings and choose Get ffmpeg.");
            var engine = new SyncEngine(Store, new Converter(ffmpeg ?? "ffmpeg.exe"));
            result = await Task.Run(() => engine.RunAsync(plan, progress, session.Token), CancellationToken.None);
        }
        catch (Exception ex)
        {
            ErrorLog.Log(ex);
            error = ex.Message;
        }
        // Let the last progress reports (queued on the UI thread) land before the final state.
        await Task.Yield();
        SyncingPresetId = null;
        session.Finish(result, error);
        _includedCache = null;

        var win = Notices;
        if (result == null) win?.ShowError(error ?? "Unknown error", $"Sync of \"{session.PresetName}\" failed");
        else if (result.Failed > 0) win?.ShowError($"{result.Failed} files couldn't be synced. See the log for details.", $"\"{session.PresetName}\" finished with errors");
        else win?.ShowInfo($"\"{session.PresetName}\": {result.Summary}");
        SyncFinished?.Invoke(this, session);
    }

    /// <summary>Hides a finished sync's progress panel.</summary>
    public void Dismiss(SyncSession s)
    {
        if (!s.IsRunning && ReferenceEquals(Session, s)) Session = null;
    }

    public void Dispose() => _poll.Stop();
}
