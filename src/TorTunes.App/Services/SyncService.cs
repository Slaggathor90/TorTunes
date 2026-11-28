using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.App.Services;

/// <summary>Presets, which destinations are connected, planning and running syncs, for the UI.</summary>
public sealed partial class SyncService : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _poll;
    private readonly Dictionary<string, bool> _connected = [];
    private Dictionary<string, HashSet<long>>? _includedCache;

    public SyncStore Store { get; }
    public PlaylistRepository Playlists { get; }

    /// <summary>Preset currently syncing (one at a time), or null.</summary>
    [ObservableProperty] public partial string? SyncingPresetId { get; set; }

    public event EventHandler? PresetsChanged;
    /// <summary>A destination was plugged in or removed.</summary>
    public event EventHandler? ConnectionChanged;

    public SyncService(DispatcherQueue ui, LibraryDb db, PlaylistRepository playlists)
    {
        _ui = ui;
        Store = new SyncStore(db);
        Playlists = playlists;
        Store.PresetsChanged += (_, _) => _ui.TryEnqueue(() => { _includedCache = null; PresetsChanged?.Invoke(this, EventArgs.Empty); });
        Playlists.Changed += (_, _) => _includedCache = null;
        App.Library.Changed += (_, _) => _includedCache = null;

        _poll = ui.CreateTimer();
        _poll.Interval = TimeSpan.FromSeconds(3);
        _poll.Tick += async (_, _) => await PollAsync();
        _poll.Start();
        _ = PollAsync();
    }

    public IReadOnlyList<Preset> Presets => Store.GetPresets();

    public bool IsConnected(Preset p) => _connected.TryGetValue(p.Id, out var c) && c;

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
        var library = App.Library.AllTracks;
        var byId = library.ToDictionary(t => t.Id);
        var target = SyncPlanner.TargetDir(root, preset);
        var manifest = ManifestFile.LoadForSync(Store, preset, target, library);
        var names = Playlists.GetAll().ToDictionary(p => p.Id, p => p.Name);
        return (SyncPlan?)SyncPlanner.Plan(preset, root, library, id => PlaylistTracks(id, byId), manifest, snapshot: snapshot,
            playlistName: id => names.GetValueOrDefault(id));
    });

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
        var library = App.Library.AllTracks;
        var byId = library.ToDictionary(t => t.Id);
        set = SelectionResolver.Resolve(p.Selection, library, id => PlaylistTracks(id, byId)).Select(t => t.Id).ToHashSet();
        _includedCache[p.Id] = set;
        return set;
    }

    public IReadOnlyList<Preset> PresetsIncluding(IReadOnlyList<Track> tracks) =>
        Presets.Where(p => { var inc = Included(p); return tracks.Any(t => inc.Contains(t.Id)); }).ToList();

    public async Task<SyncResult> RunAsync(SyncPlan plan, IProgress<SyncProgress> progress, CancellationToken ct)
    {
        if (SyncingPresetId != null) throw new InvalidOperationException("A sync is already running.");
        SyncingPresetId = plan.Preset.Id;
        try
        {
            var ffmpeg = FfmpegLocator.Find();
            if (ffmpeg == null && plan.Items.Any(i => i.NeedsConversion))
                throw new FileNotFoundException("ffmpeg.exe is needed to convert files. Install it with: winget install Gyan.FFmpeg");
            var engine = new SyncEngine(Store, new Converter(ffmpeg ?? "ffmpeg.exe"));
            return await Task.Run(() => engine.RunAsync(plan, progress, ct), CancellationToken.None);
        }
        finally
        {
            SyncingPresetId = null;
        }
    }

    public void Dispose() => _poll.Stop();
}
