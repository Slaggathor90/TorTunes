using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Controls;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Views;

/// <summary>A row of album tiles in the grid.</summary>
public sealed class AlbumRow(IReadOnlyList<Album> albums)
{
    public IReadOnlyList<Album> Albums { get; } = albums;
}

/// <summary>The expanded track list shown under the row of the clicked album.</summary>
public sealed class AlbumExpansion(Album album)
{
    public Album Album { get; } = album;
}

public sealed partial class AlbumRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Row { get; set; }
    public DataTemplate? Detail { get; set; }
    protected override DataTemplate? SelectTemplateCore(object item) => item is AlbumExpansion ? Detail : Row;
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

public sealed partial class AlbumsPage : Page
{
    private const double TileWidth = 180, TileSpacing = 24;
    private List<Album> _allAlbums = [];
    private List<Album> _albums = [];
    private readonly ObservableCollection<object> _rowItems = [];
    private readonly ObservableCollection<Album> _listItems = [];
    private string? _expandedKey;
    private int _columns = 1;

    public AlbumsPage()
    {
        InitializeComponent();
        // Both lists are updated in place (see LiveList), so edits don't make them blink or jump to the top.
        Rows.ItemsSource = _rowItems;
        AlbumList.ItemsSource = _listItems;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        if (e.Parameter is string key) _expandedKey = key;
        Reload();
        if (_expandedKey != null) ScrollToExpanded();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Reload();

    private void Reload()
    {
        var tracks = App.Library.AllTracks;
        var query = App.MainWindow.SearchText;
        var all = LiveList.ReuseAlbums(_allAlbums, Grouping.Albums(tracks));
        _allAlbums = all;
        _albums = string.IsNullOrWhiteSpace(query)
            ? all
            : all.Where(a => LibraryFilter.Apply(a.Tracks, query).Any()).ToList();
        CountText.Text = _albums.Count == 0 ? "" : $"{_albums.Count:N0}";
        EmptyText.Text = tracks.Count == 0 ? "Add a music folder in Settings to see your albums." : "No albums match your search.";
        EmptyText.Visibility = _albums.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowView();
    }

    private bool _asList;

    /// <summary>Shows either the grid of covers or the list of albums with their songs (remembered between runs).</summary>
    private void ShowView()
    {
        _asList = App.Settings.AlbumsAsList;
        GridViewButton.IsChecked = !_asList;
        ListViewButton.IsChecked = _asList;
        Rows.Visibility = _asList ? Visibility.Collapsed : Visibility.Visible;
        AlbumList.Visibility = _asList ? Visibility.Visible : Visibility.Collapsed;
        if (_asList)
        {
            _rowItems.Clear();
            LiveList.Update(_listItems, _albums, a => a.Key);
        }
        else
        {
            _listItems.Clear();
            Layout();
        }
    }

    private void SetView(bool asList)
    {
        if (asList == _asList) { ShowView(); return; }
        App.Settings.AlbumsAsList = asList;
        ShowView();
        if (_expandedKey != null) ScrollToExpanded();
    }

    private void GridView_Click(object sender, RoutedEventArgs e) => SetView(false);

    private void ListView_Click(object sender, RoutedEventArgs e) => SetView(true);

    private void Rows_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_asList) return;
        int cols = ColumnsFor(e.NewSize.Width);
        if (cols != _columns) Layout();
    }

    private int ColumnsFor(double width) =>
        Math.Max(1, (int)((width - 24 + TileSpacing) / (TileWidth + TileSpacing)));

    /// <summary>Chunks albums into rows that fit the width, inserting the expanded album under its row.</summary>
    private void Layout()
    {
        _columns = ColumnsFor(Rows.ActualWidth > 0 ? Rows.ActualWidth : 1200);
        var items = new List<object>();
        for (int i = 0; i < _albums.Count; i += _columns)
        {
            var row = _albums.Skip(i).Take(_columns).ToList();
            items.Add(new AlbumRow(row));
            var expanded = row.FirstOrDefault(a => a.Key == _expandedKey);
            if (expanded != null) items.Add(new AlbumExpansion(expanded));
        }
        // Rows whose albums didn't change keep their old object, so they stay on screen untouched.
        var reused = LiveList.Reuse(_rowItems, items, RowKey, SameRow);
        LiveList.Update(_rowItems, reused, RowKey);
        UpdateSelectionMarks();
    }

    private static string RowKey(object item) => item switch
    {
        AlbumRow r => "row:" + string.Join("\u001e", r.Albums.Select(a => a.Key)),
        AlbumExpansion x => "open:" + x.Album.Key,
        _ => "",
    };

    private static bool SameRow(object a, object b) => (a, b) switch
    {
        (AlbumRow x, AlbumRow y) => x.Albums.Count == y.Albums.Count && x.Albums.Zip(y.Albums).All(p => ReferenceEquals(p.First, p.Second)),
        (AlbumExpansion x, AlbumExpansion y) => ReferenceEquals(x.Album, y.Album),
        _ => false,
    };

    private void Tile_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not AlbumTile { Album: { } album }) return;
        _expandedKey = _expandedKey == album.Key ? null : album.Key;
        Layout();
        if (_expandedKey != null) ScrollToExpanded();
    }

    private void Tile_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is AlbumTile { Album: { } album }) App.Player.PlayTracks(album.Tracks.ToList());
    }

    private void Tile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not AlbumTile { Album: { } album } tile) return;
        TrackMenu.Build(() => album.Tracks).ShowAt(tile, e.GetPosition(tile));
        e.Handled = true;
    }

    private void ScrollToExpanded()
    {
        if (_asList)
        {
            var album = _albums.FirstOrDefault(a => a.Key == _expandedKey);
            if (album != null) DispatcherQueue.TryEnqueue(() => AlbumList.ScrollIntoView(album, ScrollIntoViewAlignment.Leading));
            return;
        }
        var items = _rowItems;
        var detail = items.OfType<AlbumExpansion>().FirstOrDefault();
        if (detail == null) return;
        var rowIndex = items.IndexOf(detail) - 1;
        DispatcherQueue.TryEnqueue(() => Rows.ScrollIntoView(items[Math.Max(0, rowIndex)], ScrollIntoViewAlignment.Default));
        DispatcherQueue.TryEnqueue(() => Rows.ScrollIntoView(detail, ScrollIntoViewAlignment.Default));
    }

    private void UpdateSelectionMarks()
    {
        AlbumTile.HighlightKey = _expandedKey;
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (var tile in FindTiles(Rows)) tile.IsSelected = tile.Album?.Key == _expandedKey;
        });
    }

    private static IEnumerable<AlbumTile> FindTiles(DependencyObject root)
    {
        int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (c is AlbumTile t) yield return t;
            else foreach (var x in FindTiles(c)) yield return x;
        }
    }
}
