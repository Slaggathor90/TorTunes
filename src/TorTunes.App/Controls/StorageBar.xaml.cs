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
        long kept = plan.KeptBytes;
        long remove = plan.ToRemoveBytes;
        long add = plan.ToAddBytes;
        long freeNow = Math.Max(0, plan.FreeBytes - add); // still free once the additions land (before freed space)

        Set(ColOther, other, total);
        Set(ColSynced, kept, total);
        Set(ColRemove, remove, total);
        Set(ColAdd, Math.Min(add, plan.FreeBytes + remove), total);
        Set(ColFree, freeNow, total);

        OtherText.Text = $"Other {Format.Bytes(other)}";
        SyncedText.Text = $"Music {Format.Bytes(kept)}";
        AddText.Text = $"To be added ~{Format.Bytes(add)}";
        RemoveText.Text = $"To be removed {Format.Bytes(remove)}";
        AddLegend.Visibility = add > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveLegend.Visibility = remove > 0 ? Visibility.Visible : Visibility.Collapsed;
        FreeText.Text = plan.ProjectedFree >= 0
            ? $"Free after sync {Format.Bytes(plan.ProjectedFree)} of {Format.Bytes(plan.TotalBytes)}"
            : $"Over by {Format.Bytes(-plan.ProjectedFree)}";
        FreeText.Foreground = plan.Fits ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                                        : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
    }

    private static void Set(ColumnDefinition c, long value, long total) =>
        c.Width = new GridLength(Math.Max(0, value) / (double)total * 1000, GridUnitType.Star);
}
