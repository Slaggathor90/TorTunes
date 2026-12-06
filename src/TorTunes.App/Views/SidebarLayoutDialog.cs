using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;

namespace TorTunes.App.Views;

/// <summary>Choose which Library pages the sidebar shows and in what order: switches to turn pages on and off, drag or arrows to reorder.</summary>
public sealed partial class SidebarLayoutDialog : ContentDialog
{
    private readonly ListView _list = new()
    {
        CanReorderItems = true, CanDragItems = true, AllowDrop = true, SelectionMode = ListViewSelectionMode.None,
    };
    private readonly TextBlock _warning = new()
    {
        Text = "Keep at least one page on.", Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
    };

    /// <summary>The layout to save, in the format <see cref="SidebarLayout.Serialize"/> writes (valid after Save).</summary>
    public string Result { get; private set; } = "";

    public SidebarLayoutDialog(string saved)
    {
        Title = "Customize sidebar";
        PrimaryButtonText = "Save";
        SecondaryButtonText = "Reset to default";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 520.0;

        Fill(SidebarLayout.Parse(saved));
        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = "Turn pages on or off, and drag them (or use the arrows) to change the order. Playlists and devices always stay below.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                },
                _list,
                _warning,
            },
        };

        SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true; // stay open, just put the default back
            _warning.Visibility = Visibility.Collapsed;
            Fill(SidebarLayout.Parse(null));
        };
        PrimaryButtonClick += (_, args) =>
        {
            var rows = Rows().ToList();
            if (!rows.Any(r => r.On)) { args.Cancel = true; _warning.Visibility = Visibility.Visible; return; }
            Result = SidebarLayout.Serialize(rows);
        };
    }

    private IEnumerable<(string Tag, bool On)> Rows() =>
        _list.Items.OfType<ListViewItem>().Select(i => ((string)i.Tag, ((ToggleSwitch)((Grid)i.Content).Children[^1]).IsOn));

    private void Fill(List<(SidebarEntry Entry, bool On)> layout)
    {
        _list.Items.Clear();
        foreach (var (entry, on) in layout) _list.Items.Add(Row(entry, on));
    }

    private ListViewItem Row(SidebarEntry entry, bool on)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon { Glyph = entry.Glyph, FontSize = 16, Width = 24 };
        var name = new TextBlock { Text = entry.Title, VerticalAlignment = VerticalAlignment.Center };
        var item = new ListViewItem { Tag = entry.Tag, Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var up = ArrowButton("", "Move up", entry.Title);
        var down = ArrowButton("", "Move down", entry.Title);
        up.Click += (_, _) => Move(item, -1);
        down.Click += (_, _) => Move(item, +1);
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0, Margin = new Thickness(8, 0, -8, 0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, $"Show {entry.Title}");
        toggle.Toggled += (_, _) => _warning.Visibility = Visibility.Collapsed;

        Grid.SetColumn(icon, 0); Grid.SetColumn(name, 1); Grid.SetColumn(up, 2); Grid.SetColumn(down, 3); Grid.SetColumn(toggle, 4);
        icon.VerticalAlignment = VerticalAlignment.Center;
        foreach (UIElement e in new UIElement[] { icon, name, up, down, toggle }) grid.Children.Add(e);
        return item;
    }

    private static Button ArrowButton(string glyph, string tooltip, string title)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(b, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{tooltip}: {title}");
        return b;
    }

    private void Move(ListViewItem item, int by)
    {
        var from = _list.Items.IndexOf(item);
        var to = from + by;
        if (from < 0 || to < 0 || to >= _list.Items.Count) return;
        _list.Items.RemoveAt(from);
        _list.Items.Insert(to, item);
    }
}
