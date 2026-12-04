using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Core.Library;

namespace TorTunes.App.Controls;

/// <summary>
/// Arrow button that orders albums by release year: up = newest first, down = oldest first. Click flips it; the choice is
/// remembered per page (<see cref="Page"/>).
/// </summary>
public sealed partial class YearSortButton : Button
{
    private readonly FontIcon _icon = new() { FontSize = 14 };
    private string _page = "";
    private bool _newestFirst;

    /// <summary>The order changed (read <see cref="NewestFirst"/>).</summary>
    public event EventHandler? Changed;

    public YearSortButton()
    {
        Content = _icon;
        Padding = new Thickness(8, 6, 8, 6);
        VerticalAlignment = VerticalAlignment.Center;
        CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        Click += (_, _) =>
        {
            _newestFirst = !_newestFirst;
            if (_page.Length > 0) App.Settings.SetSortDescending(_page + "_year", _newestFirst);
            Update();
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
            _newestFirst = App.Settings.SortDescending(value + "_year");
            Update();
        }
    }

    public bool NewestFirst => _newestFirst;

    /// <summary>Each artist's albums in the chosen year order, the artists staying in the order they come.</summary>
    public List<Album> Apply(IEnumerable<Album> albums) => Grouping.ByYear(albums, _newestFirst);

    private void Update()
    {
        _icon.Glyph = _newestFirst ? "" : ""; // up arrow / down arrow
        ToolTipService.SetToolTip(this, _newestFirst ? "Newest albums first. Click for oldest first." : "Oldest albums first. Click for newest first.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, _newestFirst ? "Show oldest albums first" : "Show newest albums first");
    }
}
