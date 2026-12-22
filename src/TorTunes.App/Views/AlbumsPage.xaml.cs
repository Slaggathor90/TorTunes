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

/// <summary>
/// Albums in one of three views: a grid of covers (resizable with the slider) that expand in place, a list of albums
/// with their songs, or a gallery with the selected album big at the top and a strip of covers below.
/// </summary>
public sealed partial class AlbumsPage : Page
{
    private const double TileSpacing = 24;
    private List<Album> _allAlbums = [];
    private List<Album> _albums = [];
    private readonly ObservableCollection<object> _rowItems = [];
    private readonly ObservableCollection<Album> _listItems = [];
    private readonly ObservableCollection<Album> _galleryItems = [];
    private string? _expandedKey;   // the album opened in the grid, or shown big in the gallery
    private int _columns = 1;
    private string _view = "grid";
    private bool _settingStrip;
    private readonly DispatcherTimer _saveSize = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public AlbumsPage()
    {
        InitializeComponent();
        // The lists are updated in place (see LiveList), so edits don't make them blink or jump to the top.
        Rows.ItemsSource = _rowItems;
        AlbumList.ItemsSource = _listItems;
        Strip.ItemsSource = _galleryItems;
        GalleryDetail.Compact = true;

        AlbumTile.Size = App.Settings.AlbumTileSize;
        SizeSlider.Minimum = AppSettings.MinTileSize;
        SizeSlider.Maximum = AppSettings.MaxTileSize;
        SizeSlider.Value = AlbumTile.Size;
        _saveSize.Tick += (_, _) => { _saveSize.Stop(); App.Settings.AlbumTileSize = (int)AlbumTile.Size; };

        // The grid has no focusable items, so the page itself takes focus and handles the arrow keys (see OnKeyDown).
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Gallery.KeyDown += Gallery_KeyDown;
    }

    /// <summary>Gives the current view keyboard focus, so the arrow keys work without clicking first.</summary>
    private void FocusView()
    {
        switch (_view)
        {
            case "gallery": KeyboardFocus.FocusList(Strip); break;
            case "grid": KeyboardFocus.FocusControl(this); break;
        }
    }

    /// <summary>
    /// Grid of covers: the arrow keys move between albums (opening each one), Enter plays it and Esc closes it.
    /// Only when the page itself has focus, so the song lists inside an open album keep their own arrow keys.
    /// </summary>
    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _view != "grid" || !ReferenceEquals(e.OriginalSource, this) || _albums.Count == 0) return;
        var i = _albums.FindIndex(a => a.Key == _expandedKey);
        int next;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Left: next = i < 0 ? 0 : i - 1; break;
            case Windows.System.VirtualKey.Right: next = i < 0 ? 0 : i + 1; break;
            case Windows.System.VirtualKey.Up: next = i < 0 ? 0 : i - _columns; break;
            case Windows.System.VirtualKey.Down: next = i < 0 ? 0 : i + _columns; break;
            case Windows.System.VirtualKey.Enter when i >= 0:
                App.Player.PlayTracks(_albums[i].Tracks.ToList());
                e.Handled = true;
                return;
            case Windows.System.VirtualKey.Escape when i >= 0:
                _expandedKey = null;
                Layout();
                e.Handled = true;
                return;
            default: return;
        }
        e.Handled = true;
        if (next < 0 || next >= _albums.Count) return;
        _expandedKey = _albums[next].Key;
        Layout();
        ScrollToExpanded();
    }

    /// <summary>Gallery: Left / Right switch album even when focus is in the album's songs or buttons.</summary>
    private void Gallery_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || ReferenceEquals(e.OriginalSource, Strip) || IsInStrip(e.OriginalSource as DependencyObject)) return;
        if (e.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right) || _galleryItems.Count == 0) return;
        var i = Strip.SelectedIndex + (e.Key == Windows.System.VirtualKey.Left ? -1 : 1);
        if (i >= 0 && i < _galleryItems.Count) Strip.SelectedIndex = i;
        e.Handled = true;
    }

    private bool IsInStrip(DependencyObject? d)
    {
        for (; d != null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, Strip)) return true;
        return false;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        if (e.Parameter is string key) _expandedKey = key;
        Reload();
        if (_expandedKey != null) ScrollToExpanded();
        FocusView();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
        if (_saveSize.IsEnabled) { _saveSize.Stop(); App.Settings.AlbumTileSize = (int)AlbumTile.Size; }
    }

    private void OnChanged(object? sender, EventArgs e) => Reload();

    private void Reload()
    {
        var tracks = App.Library.AllTracks;
        var query = App.MainWindow.SearchText;
        var all = LiveList.ReuseAlbums(_allAlbums, Grouping.Albums(tracks));
        _allAlbums = all;
        _albums = SortToggle.Apply(PageRules.MatchingAlbums(all, query));
        CountText.Text = _albums.Count == 0 ? "" : $"{_albums.Count:N0}";
        RandomToggle.IsEnabled = _albums.Count > 0;
        EmptyText.Text = tracks.Count == 0 ? "Add a music folder in Settings to see your albums." : "No albums match your search.";
        EmptyText.Visibility = _albums.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowView();
    }

    private void Sort_Changed(object? sender, EventArgs e)
    {
        Reload();
        if (_expandedKey != null) ScrollToExpanded();
    }

    /// <summary>Random album: opens it in place (or shows it big in the gallery) and scrolls to it. Never plays anything.</summary>
    private void Random_Click(object sender, RoutedEventArgs e)
    {
        var key = RandomPickers.Albums.Pick(_albums.Select(a => a.Key).ToList(), _expandedKey);
        if (key == null) return;
        _expandedKey = key;
        switch (_view)
        {
            case "gallery": ShowGallery(); break;
            case "grid": Layout(); break;
        }
        ScrollToExpanded();
    }

    /// <summary>Narrow header: only the dice, no words.</summary>
    private void Header_SizeChanged(object sender, SizeChangedEventArgs e) => RandomToggle.ShowText = e.NewSize.Width >= 900;

    /// <summary>Shows the grid of covers, the list of albums with their songs, or the gallery (remembered between runs).</summary>
    private void ShowView()
    {
        _view = App.Settings.AlbumsView;
        GridViewButton.IsChecked = _view == "grid";
        ListViewButton.IsChecked = _view == "list";
        GalleryViewButton.IsChecked = _view == "gallery";
        Rows.Visibility = _view == "grid" ? Visibility.Visible : Visibility.Collapsed;
        AlbumList.Visibility = _view == "list" ? Visibility.Visible : Visibility.Collapsed;
        Gallery.Visibility = _view == "gallery" && _albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SizePanel.Visibility = _view == "grid" ? Visibility.Visible : Visibility.Collapsed;

        if (_view != "grid") _rowItems.Clear();
        if (_view != "list") _listItems.Clear();
        if (_view != "gallery") { _galleryItems.Clear(); GalleryDetail.DataContext = null; }

        switch (_view)
        {
            case "list": LiveList.Update(_listItems, _albums, a => a.Key); break;
            case "gallery": ShowGallery(); break;
            default: Layout(); break;
        }
    }

    private void SetView(string view)
    {
        if (view == _view) { ShowView(); return; }
        App.Settings.AlbumsView = view;
        ShowView();
        if (_expandedKey != null) ScrollToExpanded();
        FocusView();
    }

    private void GridView_Click(object sender, RoutedEventArgs e) => SetView("grid");

    private void ListView_Click(object sender, RoutedEventArgs e) => SetView("list");

    private void GalleryView_Click(object sender, RoutedEventArgs e) => SetView("gallery");

    // ---------------- grid ----------------

    private void SizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (Rows == null) return; // during InitializeComponent
        var size = Math.Round(e.NewValue / 10) * 10;
        if (size == AlbumTile.Size) return;
        AlbumTile.Size = size;
        foreach (var tile in FindTiles(Rows)) tile.ApplySize();
        if (_view == "grid") Layout();
        _saveSize.Stop();
        _saveSize.Start();
    }

    private void Rows_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_view != "grid") return;
        int cols = ColumnsFor(e.NewSize.Width);
        if (cols != _columns) Layout();
    }

    private static int ColumnsFor(double width) =>
        Math.Max(1, (int)((width - 24 + TileSpacing) / (AlbumTile.Size + TileSpacing)));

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
        KeyboardFocus.FocusControl(this); // the arrow keys carry on from the clicked album
    }

    private void Tile_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is AlbumTile { Album: { } album }) App.Player.PlayTracks(album.Tracks.ToList());
    }

    private void Tile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not AlbumTile { Album: { } album } tile) return;
        TrackMenu.Build(() => album.Tracks, isAlbum: true).ShowAt(tile, e.GetPosition(tile));
        e.Handled = true;
    }

    // ---------------- gallery ----------------

    private Album? GalleryAlbum => _albums.FirstOrDefault(a => a.Key == _expandedKey) ?? _albums.FirstOrDefault();

    private void ShowGallery()
    {
        _settingStrip = true;
        try
        {
            LiveList.Update(_galleryItems, _albums, a => a.Key);
            var album = GalleryAlbum;
            if (!ReferenceEquals(Strip.SelectedItem, album)) Strip.SelectedItem = album;
            ShowGalleryAlbum(album);
        }
        finally { _settingStrip = false; }
    }

    private async void ShowGalleryAlbum(Album? album)
    {
        var old = GalleryDetail.DataContext as Album;
        GalleryDetail.DataContext = album;
        if (album == null) { GalleryImage.Source = null; return; }
        if (AlbumTile.SameCover(old, album) && GalleryImage.Source != null) return; // same picture: don't flash it
        GalleryImage.Source = null;
        var src = await CoverLoader.LoadAsync(album.CoverTrack, 800);
        if (ReferenceEquals(GalleryDetail.DataContext, album)) GalleryImage.Source = src;
    }

    private void Strip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingStrip || Strip.SelectedItem is not Album album) return;
        _expandedKey = album.Key;
        ShowGalleryAlbum(album);
        Strip.ScrollIntoView(album);
    }

    private void Strip_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Album album) App.Player.PlayTracks(album.Tracks.ToList());
    }

    private void Strip_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not Album album) return;
        TrackMenu.Build(() => album.Tracks, isAlbum: true).ShowAt(Strip, e.GetPosition(Strip));
        e.Handled = true;
    }

    /// <summary>The big cover fills the height it has, up to about half the width (the songs need the rest).</summary>
    private void GalleryTop_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var size = Math.Max(160, Math.Min(e.NewSize.Height, e.NewSize.Width * 0.5));
        GalleryCover.Width = GalleryCover.Height = Math.Floor(size);
    }

    private void GalleryCover_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GalleryDetail.DataContext is Album album) App.Player.PlayTracks(album.Tracks.ToList());
    }

    private void GalleryCover_DragOver(object sender, DragEventArgs e)
    {
        if (GalleryDetail.DataContext is not Album || !CoverDrop.CanAccept(e.DataView)) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Set as album cover";
        GalleryCover.BorderThickness = new Thickness(3);
    }

    private void GalleryCover_DragStarting(UIElement sender, DragStartingEventArgs e) => TrackDrag.Begin(e, GalleryDetail.DataContext);

    private void Drag_ItemsStarting(object sender, DragItemsStartingEventArgs e) => TrackDrag.Begin(e);

    private void GalleryCover_DragLeave(object sender, DragEventArgs e) => GalleryCover.BorderThickness = new Thickness(0);

    private async void GalleryCover_Drop(object sender, DragEventArgs e)
    {
        GalleryCover.BorderThickness = new Thickness(0);
        if (GalleryDetail.DataContext is not Album album) return;
        var def = e.GetDeferral();
        try
        {
            var bytes = await CoverDrop.ReadImageAsync(e.DataView);
            if (bytes != null) await CoverDrop.ApplyAsync(XamlRoot, album.Tracks, bytes);
        }
        finally { def.Complete(); }
    }

    // ---------------- shared ----------------

    private void ScrollToExpanded()
    {
        switch (_view)
        {
            case "list":
            {
                var album = _albums.FirstOrDefault(a => a.Key == _expandedKey);
                if (album != null) DispatcherQueue.TryEnqueue(() => AlbumList.ScrollIntoView(album, ScrollIntoViewAlignment.Leading));
                return;
            }
            case "gallery":
            {
                if (Strip.SelectedItem is { } album) DispatcherQueue.TryEnqueue(() => Strip.ScrollIntoView(album));
                return;
            }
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
