using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TorTunes.App.Controls;

/// <summary>
/// "A–Z" / "Z–A" button for a library page. Click flips the order; the choice is remembered per page (<see cref="Page"/>).
/// </summary>
public sealed partial class SortButton : Button
{
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _page = "";
    private bool _descending;

    /// <summary>The order changed (read <see cref="Descending"/>).</summary>
    public event EventHandler? Changed;

    public SortButton()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new FontIcon { Glyph = "", FontSize = 12 });
        content.Children.Add(_text);
        Content = content;
        // A Button subclass doesn't pick up the app's rounded button style by itself.
        CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        Click += (_, _) =>
        {
            Descending = !Descending;
            if (_page.Length > 0) App.Settings.SetSortDescending(_page, Descending);
            Changed?.Invoke(this, EventArgs.Empty);
        };
        Update();
    }

    /// <summary>Which page this sorts, for remembering the choice ("albums", "artists", …). Loads the saved order.</summary>
    public string Page
    {
        get => _page;
        set
        {
            _page = value;
            _descending = App.Settings.SortDescending(value);
            Update();
        }
    }

    public bool Descending
    {
        get => _descending;
        set { _descending = value; Update(); }
    }

    /// <summary>The list in the chosen order (it's already A to Z).</summary>
    public List<T> Apply<T>(IEnumerable<T> ascending)
    {
        var list = ascending.ToList();
        if (_descending) list.Reverse();
        return list;
    }

    private void Update()
    {
        _text.Text = _descending ? "Z–A" : "A–Z";
        ToolTipService.SetToolTip(this, _descending ? "Sorted Z to A. Click for A to Z." : "Sorted A to Z. Click for Z to A.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, _descending ? "Sort A to Z" : "Sort Z to A");
    }
}
