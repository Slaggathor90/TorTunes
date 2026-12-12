using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Sync;

namespace TorTunes.App.Controls;

/// <summary>
/// iTunes-style capacity bar (SPEC §7.2): other files | music staying | music to be removed | music to be added | free.
/// Sizes of files that will be converted are estimates until they're written.
/// </summary>
public sealed partial class StorageBar : UserControl
{
    public StorageBar()
    {
        InitializeComponent();
    }

    public void Update(SyncPlan plan)
    {
        long total = Math.Max(1, plan.TotalBytes);
        long other = plan.OtherBytes;
        // Tag-only edits are made in place on the card's copy: the file stays where it is, so it belongs to "Music", not to
        // both the added and the removed part (the plan counts it in both; free space still nets out the same).
        var tagEdits = plan.Of(PlanAction.UpdateTags).ToList();
        long tagNew = tagEdits.Sum(i => i.EstimatedSize);
        long tagOld = tagEdits.Sum(i => i.ExistingSize);
        long kept = plan.KeptBytes + tagOld;
        long remove = plan.ToRemoveBytes - tagOld;
        long add = plan.ToAddBytes - tagNew;
        long freeNow = Math.Max(0, plan.FreeBytes - add); // still free once the additions land (before freed space)

        Set(ColOther, other, total);
        Set(ColSynced, kept, total);
        Set(ColRemove, remove, total);
        Set(ColAdd, Math.Min(add, plan.FreeBytes + remove), total);
        Set(ColFree, freeNow, total);

        OtherText.Text = $"Other {Format.Bytes(other)}";
        SyncedText.Text = tagEdits.Count > 0 && tagOld > 0
            ? $"Music {Format.Bytes(kept)} · {tagEdits.Count} edits ({Format.Bytes(tagOld)})"
            : $"Music {Format.Bytes(kept)}";
        // Updated songs (tag edits, re-conversions, repairs) are written again, so their old copy shows in the red part
        // and the new one in the green part. Say so, instead of calling everything "added" and "removed".
        long added = plan.Of(PlanAction.Add).Sum(i => i.EstimatedSize);
        long updated = add - added; // re-conversions and repairs (tag edits are counted in "Music" above)
        long deleted = plan.Of(PlanAction.Delete).Sum(i => i.ExistingSize);
        long replaced = remove - deleted;
        AddText.Text = Join(added > 0 ? $"To be added ~{Format.Bytes(added)}" : null,
                            updated > 0 ? $"Updated ~{Format.Bytes(updated)}" : null);
        RemoveText.Text = Join(deleted > 0 ? $"To be removed {Format.Bytes(deleted)}" : null,
                               replaced > 0 ? $"Old versions replaced {Format.Bytes(replaced)}" : null);
        AddLegend.Visibility = add > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveLegend.Visibility = remove > 0 ? Visibility.Visible : Visibility.Collapsed;
        FreeText.Text = plan.ProjectedFree >= 0
            ? $"Free after sync {Format.Bytes(plan.ProjectedFree)} of {Format.Bytes(plan.TotalBytes)}"
            : $"Over by {Format.Bytes(-plan.ProjectedFree)}";
        if (plan.Fits) FreeText.ClearValue(TextBlock.ForegroundProperty); // the normal text colour
        else FreeText.Foreground = ThemeBrushes.Critical;
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => p != null));

    private static void Set(ColumnDefinition c, long value, long total) =>
        c.Width = new GridLength(Math.Max(0, value) / (double)total * 1000, GridUnitType.Star);
}
