using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Sync;

namespace TorTunes.App.Views;

/// <summary>Shows what a sync will do before it runs (SPEC §7.4): additions, updates, tag-only updates, deletions, net storage.</summary>
public sealed partial class SyncPreviewDialog : ContentDialog
{
    public SyncPreviewDialog(SyncPlan plan)
    {
        Title = $"Sync \"{plan.Preset.Name}\"?";
        PrimaryButtonText = "Sync";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 760.0;

        var panel = new StackPanel { Spacing = 12, Width = 640 };
        var net = plan.NetChange;
        panel.Children.Add(new TextBlock
        {
            Text = $"Net storage change: {(net >= 0 ? "+" : "−")}{Format.Bytes(Math.Abs(net))}{(plan.Items.Any(i => i.NeedsConversion) ? " (estimated)" : "")}. " +
                   $"Free afterwards: about {Format.Bytes(plan.ProjectedFree)}.",
            TextWrapping = TextWrapping.Wrap,
        });

        void Section(string title, string glyph, IEnumerable<PlanItem> items, Func<PlanItem, string> line)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            header.Children.Add(new TextBlock { Text = $"{title} ({list.Count:N0})" });
            var lines = new StackPanel { Spacing = 2 };
            foreach (var i in list.Take(200))
                lines.Children.Add(new TextBlock { Text = line(i), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            if (list.Count > 200)
                lines.Children.Add(new TextBlock { Text = $"…and {list.Count - 200:N0} more", FontSize = 12, Opacity = 0.7 });
            panel.Children.Add(new Expander
            {
                Header = header, Content = new ScrollViewer { Content = lines, MaxHeight = 220 },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
        }

        string Conv(PlanItem i) => i.Decision?.Action == FileAction.Convert ? $"  ·  {i.Track!.FormatLabel} → {i.Decision.Label}" : "";

        Section("Add", "", plan.Of(PlanAction.Add), i => i.DestPath + Conv(i));
        Section("Update (audio or conversion changed)", "",
            plan.Items.Where(i => i.Action is PlanAction.Replace or PlanAction.Repair), i => $"{i.DestPath}  ·  {i.Reason}{Conv(i)}");
        Section("Update tags only", "", plan.Of(PlanAction.UpdateTags),
            i => i.PathChanged ? $"{i.Existing!.DestPath} → {i.DestPath}" : i.DestPath);
        Section("Rename", "", plan.Of(PlanAction.Move), i => $"{i.Existing!.DestPath} → {i.DestPath}");
        Section("Delete from the device", "", plan.Of(PlanAction.Delete), i => $"{i.DestPath}  ·  {i.Reason}");

        var skip = new CheckBox { Content = "Don't show this preview again (change in Settings)", Margin = new Thickness(0, 4, 0, 0) };
        PrimaryButtonClick += (_, _) => { if (skip.IsChecked == true) App.Settings.SyncPreview = false; };
        panel.Children.Add(skip);

        Content = new ScrollViewer { Content = panel, MaxHeight = 560 };
    }
}
