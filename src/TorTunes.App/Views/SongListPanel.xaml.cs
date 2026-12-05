using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TorTunes.App.Services;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>
/// One song in the album's song list: its number, artist and title, editable in place. Remembers which of those
/// you typed in, so only those override the album fields above (and the "feat." option leaves them alone).
/// </summary>
public sealed partial class SongRow : ObservableObject
{
    private bool _quiet;
    private readonly bool _ready;

    public SongRow(Track track, bool moveFeatured, bool? included = null)
    {
        Track = track;
        CheckVisibility = included == null ? Visibility.Collapsed : Visibility.Visible;
        IsIncluded = included ?? true;
        _quiet = true;
        Number = track.TrackNo > 0 ? track.TrackNo.ToString("00") : "";
        _quiet = false;
        SetFeaturing(moveFeatured);
        _ready = true;
    }

    public Track Track { get; }

    [ObservableProperty] public partial string Number { get; set; } = "";
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial string Title { get; set; } = "";

    /// <summary>The tick box (Import only): untick to leave the song out.</summary>
    [ObservableProperty] public partial bool? IsIncluded { get; set; } = true;
    public bool Included => IsIncluded != false;
    public Visibility CheckVisibility { get; }
    public double RowOpacity => Included ? 1 : 0.45;

    /// <summary>The tick box changed (by a click, or by the header's tick-all box).</summary>
    public event Action<SongRow>? IncludedChanged;

    partial void OnIsIncludedChanged(bool? value)
    {
        OnPropertyChanged(nameof(RowOpacity));
        if (_ready) IncludedChanged?.Invoke(this);
    }

    public bool NumberTyped { get; private set; }
    public bool ArtistTyped { get; private set; }
    public bool TitleTyped { get; private set; }

    partial void OnNumberChanged(string value) { if (_ready && !_quiet) NumberTyped = true; }
    partial void OnArtistChanged(string value) { if (_ready && !_quiet) ArtistTyped = true; }
    partial void OnTitleChanged(string value) { if (_ready && !_quiet) TitleTyped = true; }

    public string Time => Format.Time(Track.Duration);
    public string FileName => Path.GetFileName(Track.Path);
    public string FilePath => Track.Path;

    /// <summary>Shows the artist and title with "feat." artists moved into the title, or as they are. Typed cells stay.</summary>
    public void SetFeaturing(bool on)
    {
        var artist = Track.Artist ?? "";
        var title = Track.Title ?? "";
        var (a, t) = on ? Featuring.MoveToTitle(artist, title) : (artist, title);
        _quiet = true;
        try
        {
            if (!ArtistTyped) Artist = a;
            if (!TitleTyped) Title = t;
        }
        finally { _quiet = false; }
    }

    /// <summary>
    /// Folds what was typed in this row into <paramref name="c"/> (the album-wide changes for this song). Typed cells
    /// win over the album fields; a typed value that matches the file is no change.
    /// </summary>
    public void ApplyTo(TagChanges c)
    {
        if (ArtistTyped) c.Artist = Artist.Trim() == (Track.Artist ?? "") ? null : Artist.Trim();
        if (TitleTyped) c.Title = Title.Trim() == (Track.Title ?? "") ? null : Title.Trim();
        if (NumberTyped)
        {
            var n = int.TryParse(Number.Trim(), out var v) ? v : 0;
            c.TrackNo = n == Track.TrackNo ? null : n;
        }
    }
}

/// <summary>
/// The songs of one album as a small editable grid: change track numbers, artists and titles one by one without
/// Look Up Online. Hover shows the full text; right-click shows the file in File Explorer.
/// </summary>
public sealed partial class SongListPanel : UserControl
{
    private List<SongRow> _rows = [];

    public SongListPanel() => InitializeComponent();

    /// <summary>The rows, in the order the songs were loaded.</summary>
    public IReadOnlyList<SongRow> Rows => _rows;

    private const string EditHint = "Songs: click a number, artist or title to change it.";
    private bool _bulk;

    /// <summary>Any song was ticked or unticked (once per click, also for the tick-all box).</summary>
    public event Action? IncludedChanged;

    /// <summary>
    /// Shows these songs. With <paramref name="included"/> (Import), each row gets a tick box, ticked when it says so.
    /// </summary>
    public void Load(IReadOnlyList<Track> tracks, bool moveFeatured, Func<Track, bool>? included = null)
    {
        _rows = tracks.Select(t => new SongRow(t, moveFeatured, included == null ? null : included(t))).ToList();
        foreach (var r in _rows) r.IncludedChanged += Row_IncludedChanged;
        // Import: songs can be marked (click a row's time or file name; Ctrl/Shift+click, Ctrl+A) to tick or untick several at once
        List.SelectionMode = included == null ? ListViewSelectionMode.None : ListViewSelectionMode.Extended;
        List.ItemsSource = _rows;
        AllCheck.Visibility = included == null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = included == null ? EditHint : EditHint + " Untick songs you don't want to import; click file names (Ctrl/Shift for more) to untick several at once.";
        UpdateAllCheck();
    }

    private List<SongRow> Marked => List.SelectedItems.OfType<SongRow>().ToList();

    private void Row_IncludedChanged(SongRow row)
    {
        if (_bulk) return;
        // Ticking or unticking a marked song does the same to every marked song
        var marked = Marked;
        if (marked.Count > 1 && marked.Contains(row)) SetIncluded(marked, row.Included, notify: false);
        UpdateAllCheck();
        IncludedChanged?.Invoke();
    }

    private void SetIncluded(IEnumerable<SongRow> rows, bool on, bool notify = true)
    {
        _bulk = true;
        try { foreach (var r in rows) r.IsIncluded = on; }
        finally { _bulk = false; }
        if (!notify) return;
        UpdateAllCheck();
        IncludedChanged?.Invoke();
    }

    /// <summary>The header box: ticked when every song is, empty when none is, a dash in between.</summary>
    private void UpdateAllCheck()
    {
        var on = _rows.Count(r => r.Included);
        AllCheck.IsChecked = on == _rows.Count ? true : on == 0 ? false : null;
    }

    private void AllCheck_Click(object sender, RoutedEventArgs e)
    {
        var on = AllCheck.IsChecked == true;
        _bulk = true;
        try { foreach (var r in _rows) r.IsIncluded = on; }
        finally { _bulk = false; }
        UpdateAllCheck();
        IncludedChanged?.Invoke();
    }

    public void SetFeaturing(bool on)
    {
        foreach (var r in _rows) r.SetFeaturing(on);
    }

    private const string AddedTag = "tortunes-copy";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase, object> Hooked = new();

    /// <summary>
    /// The title box keeps its own Cut/Copy/Paste menu (for editing), with "Copy title" and "Copy file name" added,
    /// so the whole title can be copied without selecting it first.
    /// </summary>
    private void Title_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { ContextFlyout: TextCommandBarFlyout flyout } || Hooked.TryGetValue(flyout, out _)) return;
        Hooked.Add(flyout, new object());
        flyout.Opening += (_, _) =>
        {
            foreach (var old in flyout.SecondaryCommands.OfType<AppBarButton>().Where(b => AddedTag.Equals(b.Tag)).ToList())
                flyout.SecondaryCommands.Remove(old);
            // The menu may be shared by several boxes: its target says which row was right-clicked.
            if ((flyout.Target as FrameworkElement)?.DataContext is not SongRow row) return;
            flyout.SecondaryCommands.Add(CopyButton("Copy title", row.Title));
            flyout.SecondaryCommands.Add(CopyButton("Copy file name", row.FileName));
        };
    }

    private static AppBarButton CopyButton(string label, string text)
    {
        var b = new AppBarButton { Label = label, Tag = AddedTag, Icon = new FontIcon { Glyph = "î£ˆ" } };
        b.Click += (_, _) => CopyText(text);
        return b;
    }

    private static void CopyText(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text ?? "");
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }

    /// <summary>Track numbers: digits only.</summary>
    private void Number_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args) =>
        args.Cancel = !args.NewText.All(char.IsAsciiDigit);

    private void Row_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SongRow row } el) return;
        var menu = new MenuFlyout();
        if (List.SelectionMode != ListViewSelectionMode.None)
        {
            // Like File Explorer: right-clicking a song that isn't marked marks just that one
            if (!List.SelectedItems.Contains(row))
            {
                List.SelectedItems.Clear();
                List.SelectedItems.Add(row);
            }
            var marked = Marked;
            var what = marked.Count == 1 ? "song" : $"{marked.Count} marked songs";
            if (marked.Any(r => !r.Included))
                menu.Items.Add(TrackMenu.Item($"Tick {what}", "", () => SetIncluded(marked, true)));
            if (marked.Any(r => r.Included))
                menu.Items.Add(TrackMenu.Item($"Untick {what}", "", () => SetIncluded(marked, false)));
            menu.Items.Add(new MenuFlyoutSeparator());
            if (marked.Count < _rows.Count)
                menu.Items.Add(TrackMenu.Item("Mark all", "", () => List.SelectAll()));
            menu.Items.Add(TrackMenu.Item("Unmark all", "", () => List.SelectedItems.Clear()));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(TrackMenu.Item("Copy title", "î£ˆ", () => CopyText(row.Title)));
        menu.Items.Add(TrackMenu.Item("Copy file name", "î£ˆ", () => CopyText(row.FileName)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TrackMenu.Item("Show in File Explorer", "î ¸", () =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{row.FilePath}\"")));
        if (e.TryGetPosition(el, out var at)) menu.ShowAt(el, at);
        else menu.ShowAt(el);
        e.Handled = true;
    }
}
