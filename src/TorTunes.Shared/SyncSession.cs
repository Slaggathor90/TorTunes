using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TorTunes.Sync;

namespace TorTunes.Shared;

/// <summary>
/// A sync in progress (or just finished). Lives in <see cref="SyncService"/>, not in the device page, so the sync
/// keeps its progress list and Stop button while you browse elsewhere; the page shows it again when you come back.
/// All properties change on the UI thread.
/// </summary>
public sealed partial class SyncSession : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<SyncPlanItemKey, ProgressRow> _byItem = [];

    public SyncSession(string presetId, string presetName)
    {
        PresetId = presetId;
        PresetName = presetName;
        Title = $"Syncing \"{presetName}\"…";
    }

    public string PresetId { get; }
    public string PresetName { get; }
    public CancellationToken Token => _cts.Token;

    /// <summary>Newest first, capped at 1000 rows.</summary>
    public ObservableCollection<ProgressRow> Rows { get; } = [];

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "Starting…";
    /// <summary>"About 12 min left · 18 MB/s" once the sync has been writing for a few seconds; empty before and after.</summary>
    [ObservableProperty] public partial string TimeLeft { get; set; } = "";
    [ObservableProperty] public partial int Done { get; set; }
    [ObservableProperty] public partial int Total { get; set; } = 1;
    [ObservableProperty] public partial bool IsRunning { get; set; } = true;
    [ObservableProperty] public partial bool StopRequested { get; set; }
    [ObservableProperty] public partial string? LogPath { get; set; }
    [ObservableProperty] public partial SyncResult? Result { get; set; }

    public void Stop()
    {
        if (!IsRunning || StopRequested) return;
        StopRequested = true;
        Title = "Stopping after the current file…";
        _cts.Cancel();
    }

    internal void Report(SyncProgress p)
    {
        Total = Math.Max(1, p.Total);
        Done = p.Done;
        Status = p.CurrentFile == null ? $"{p.Done} of {p.Total}" : $"{p.Done} of {p.Total} · {p.CurrentFile}";
        if (p.Remaining is { } left && IsRunning)
            TimeLeft = p.BytesPerSecond > 0 ? $"{SyncEta.Describe(left)} · {Format.Bytes((long)p.BytesPerSecond)}/s" : SyncEta.Describe(left);
        if (p.Event is not { } ev) return;
        var key = new SyncPlanItemKey(ev.Item.DestPath);
        if (!_byItem.TryGetValue(key, out var row))
        {
            row = new ProgressRow { Path = ev.Item.DestPath };
            _byItem[key] = row;
            Rows.Insert(0, row);
            if (Rows.Count > 1000)
            {
                _byItem.Remove(new SyncPlanItemKey(Rows[^1].Path));
                Rows.RemoveAt(Rows.Count - 1);
            }
        }
        row.Activity = ev.Status == FileStatus.Done && ev.ActualSize > 0 ? $"{ev.Activity} · {Format.Bytes(ev.ActualSize)}" : ev.Activity;
        row.Glyph = ev.Status switch { FileStatus.Started => "", FileStatus.Done => "", FileStatus.Failed => "", _ => "" };
        row.State = ev.Status.ToString();
        row.Error = ev.Error;
    }

    internal void Finish(SyncResult? result, string? error)
    {
        IsRunning = false;
        TimeLeft = "";
        Result = result;
        LogPath = result?.LogPath;
        if (result != null)
        {
            Title = result.Cancelled ? "Sync stopped" : result.Failed > 0 ? "Sync finished with errors" : "Sync complete";
            Status = result.Summary;
            Done = Total;
        }
        else
        {
            Title = "Sync failed";
            Status = error ?? "";
        }
    }

    private readonly record struct SyncPlanItemKey(string DestPath);
}
