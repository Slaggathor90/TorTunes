using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using TorTunes.App.Services;
using TorTunes.Core.Models;
using TorTunes.Sync;

namespace TorTunes.App.Views;

/// <summary>A row in the selection tree.</summary>
public sealed partial class SelectionRow(SelectionNode node) : ObservableObject
{
    public SelectionNode Node { get; } = node;
    public string Name => Node.Name;
    public string Detail => Node.Detail;
    public Thickness Indent => new(Node.Depth * 20, 0, 0, 0);
    public Visibility ChevronVisibility => Node.HasChildren ? Visibility.Visible : Visibility.Collapsed;
    public string Chevron => Node.IsExpanded ? "" : "";
    public bool IsGroup => Node.Kind is NodeKind.ArtistsGroup or NodeKind.PlaylistsGroup;
    public Windows.UI.Text.FontWeight Weight => IsGroup ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    public bool? IsChecked => Node.State switch { CheckState.Checked => true, CheckState.Unchecked => false, _ => null };

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(Chevron));
    }
}

public enum ContentStatus { Synced, Converted, Pending, OutOfDate, WillBeRemoved }

/// <summary>A row in the device contents list (SPEC §8).</summary>
public sealed class ContentRow
{
    public required PlanItem Item { get; init; }
    public required ContentStatus Status { get; init; }
    public required string Badge { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public string Size { get; init; } = "";
    public string Note { get; init; } = "";
    public Track? Track { get; init; }

    public static ContentRow From(PlanItem i, IReadOnlyDictionary<string, Track>? mastersByKey = null)
    {
        var t = i.Track ?? (i.Existing != null && mastersByKey != null && mastersByKey.TryGetValue(i.Existing.MasterKey, out var m) ? m : null);
        var e = i.Existing;
        string convertLabel(Track tr, FileDecision d) =>
            $"{(tr.BitDepth > 0 ? tr.BitDepth.ToString() : "?")}/{tr.SampleRate / 1000.0:0.#} → {d.OutBitDepth}/{d.OutSampleRate / 1000.0:0.#}";

        ContentStatus status;
        string badge;
        string note = i.Reason;
        switch (i.Action)
        {
            case PlanAction.Unchanged when e?.Action == "converted" && t != null:
                status = ContentStatus.Converted; badge = "Converted " + convertLabel(t, i.Decision!); note = ""; break;
            case PlanAction.Unchanged:
                status = ContentStatus.Synced; badge = "Synced"; note = ""; break;
            case PlanAction.Add:
                status = ContentStatus.Pending;
                badge = i.Decision?.Action == FileAction.Convert && t != null ? "Pending · " + convertLabel(t, i.Decision) : "Pending";
                break;
            case PlanAction.Delete:
                status = ContentStatus.WillBeRemoved; badge = "Will be removed"; break;
            default:
                status = ContentStatus.OutOfDate; badge = "Out of date"; break;
        }

        var title = t?.DisplayTitle ?? Path.GetFileNameWithoutExtension(i.DestPath);
        var subtitle = t != null ? $"{t.GroupArtist} — {t.Album}" : i.DestPath;
        long size = i.Action switch
        {
            PlanAction.Unchanged or PlanAction.Move or PlanAction.Delete => i.ExistingSize > 0 ? i.ExistingSize : e?.OutSize ?? 0,
            _ => i.EstimatedSize,
        };
        var sizeText = size > 0 ? (i.Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair && i.Decision?.Action == FileAction.Convert ? "~" : "") + Format.Bytes(size) : "";
        return new ContentRow { Item = i, Track = t, Status = status, Badge = badge, Title = title, Subtitle = subtitle, Size = sizeText, Note = note };
    }
}

/// <summary>A row in the live sync progress list.</summary>
public sealed partial class ProgressRow : ObservableObject
{
    public required string Path { get; init; }
    [ObservableProperty] public partial string Activity { get; set; } = "";
    [ObservableProperty] public partial string Glyph { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
}
