using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.Shared;

/// <summary>
/// The short texts on a sync preset's page, written once so Windows and Mac say the same thing:
/// the "Next sync" line, its hover details, the song count when the card is out, and why Sync is greyed out.
/// </summary>
public static class SyncSummary
{
    /// <summary>Songs in the manifest. Covers and playlist files are in the manifest too, but they aren't songs.</summary>
    public static int SongCount(IEnumerable<ManifestEntry> manifest) => manifest.Count(m => m.Kind == EntryKind.Track);

    public static string OfflineSongsText(IEnumerable<ManifestEntry> manifest)
    {
        var n = SongCount(manifest);
        return n == 0 ? "" : $"{n:N0} songs at last sync";
    }

    /// <summary>"12 new · 3 edits · 2 removals". A part that is 0 is left out.</summary>
    public static string NextLine(SyncPlan plan)
    {
        int added = plan.Count(PlanAction.Add);
        int edits = plan.Count(PlanAction.Replace) + plan.Count(PlanAction.UpdateTags) + plan.Count(PlanAction.Repair) + plan.Count(PlanAction.Move);
        int removed = plan.Count(PlanAction.Delete);
        var parts = new List<string>();
        if (added > 0) parts.Add($"{added:N0} new");
        if (edits > 0) parts.Add($"{edits:N0} {(edits == 1 ? "edit" : "edits")}");
        if (removed > 0) parts.Add($"{removed:N0} {(removed == 1 ? "removal" : "removals")}");
        if (parts.Count > 0) return "Next sync: " + string.Join(" · ", parts);
        return plan.HasChanges ? "Next sync: small updates" : "Up to date";
    }

    /// <summary>The hover text: where the new and changed songs come from, and how much gets written.</summary>
    public static string NextDetail(SyncPlan plan, bool offline = false)
    {
        var lines = new List<string>();
        int convert = plan.Items.Count(i => i.NeedsConversion);
        int copy = plan.Items.Count(i => i.Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair) - convert;
        int tags = plan.Count(PlanAction.UpdateTags), moved = plan.Count(PlanAction.Move), removed = plan.Count(PlanAction.Delete);
        if (copy > 0) lines.Add($"{copy:N0} straight {(copy == 1 ? "copy" : "copies")}");
        if (convert > 0) lines.Add($"{convert:N0} converting");
        if (tags > 0) lines.Add($"{tags:N0} tag-only {(tags == 1 ? "edit" : "edits")}");
        if (moved > 0) lines.Add($"{moved:N0} renamed");
        if (removed > 0) lines.Add($"{removed:N0} removed");
        if (plan.ToAddBytes > 0) lines.Add($"About {Format.Bytes(plan.ToAddBytes)} to write");
        if (lines.Count == 0) lines.Add("Nothing to do.");
        if (offline) lines.Add("Based on the last sync. Anything changed on the card since then isn't counted.");
        return string.Join("\n", lines);
    }

    /// <summary>Why the Sync button is greyed out, or null when it isn't.</summary>
    public static string? SyncDisabledReason(Preset p, bool connected, bool anotherSyncRunning)
    {
        if (anotherSyncRunning) return "Another sync is running.";
        if (connected) return null;
        if (!p.Destination.IsChosen) return "Choose where to sync in Settings.";
        return p.Destination.Kind == DestinationKind.Volume
            ? $"Insert \"{p.Destination.DisplayName}\" to sync."
            : $"The folder {p.Destination.FolderPath} isn't available.";
    }
}
