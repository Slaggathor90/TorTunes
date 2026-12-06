using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Views;

/// <summary>A hearted artist in Favorites, with its stable id for the heart.</summary>
public sealed record FavoriteArtistRow(Artist Artist, string Uid);

public sealed partial class SongsPage : Page, ITrackSelectionSource
{
    private string _sortKey = "Artist";
    private bool _sortDesc;

    private List<Track> _items = [];
    private ObservableCollection<Track> _view = [];

    public SongsPage()
    {
        InitializeComponent();
        _sortDesc = SortToggle.Descending;
        TrackMenu.Attach(List, () => SelectedTracks, PlayFromSelection);
    }

    /// <summary>"Play" on a selection: one song plays the list from there; several play just those.</summary>
    private void PlayFromSelection(IReadOnlyList<Track> sel)
    {
        if (sel.Count == 1)
        {
            var i = _items.IndexOf(sel[0]);
            if (i >= 0) { App.Player.PlayTracks(_items, i); return; }
        }
        App.Player.PlayTracks(sel);
    }

    /// <summary>
    /// The Favorites view (navigation parameter "favorites"): favorite songs in this same list, or hearted albums or
    /// artists, picked with the buttons top right.
    /// </summary>
    private bool _favoritesOnly;
    private string _favView = "songs";
    private List<Album> _favAlbums = [];
    private readonly ObservableCollection<Album> _favAlbumView = [];
    private readonly ObservableCollection<FavoriteArtistRow> _favArtistView = [];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _favoritesOnly = e.Parameter as string == "favorites";
        TitleText.Text = _favoritesOnly ? "Favorites" : "Songs";
        if (_favoritesOnly)
        {
            FavAlbums.ItemsSource = _favAlbumView;
            FavArtists.ItemsSource = _favArtistView;
            FavoritesViews.Visibility = Visibility.Visible;
            ShowFavoritesView(App.Settings.FavoritesView, refresh: false);
        }
        App.Library.Changed += OnLibraryChanged;
        App.MainWindow.SearchChanged += OnSearchChanged;
        App.Favorites.Changed += OnFavoritesChanged;
        Refresh();
        var revealId = e.Parameter as long? ?? App.MainWindow.PendingReveal?.TrackId;
        if (revealId is { } id && _items.FirstOrDefault(t => t.Id == id) is { } target)
        {
            // Revealed from elsewhere (e.g. the device view): select it and scroll to it.
            List.SelectedItems.Clear();
            List.SelectedItem = target;
            DispatcherQueue.TryEnqueue(() => List.ScrollIntoView(target, ScrollIntoViewAlignment.Leading));
        }
        KeyboardFocus.FocusList(List);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnLibraryChanged;
        App.MainWindow.SearchChanged -= OnSearchChanged;
        App.Favorites.Changed -= OnFavoritesChanged;
    }

    // The hearts redraw themselves; the list only changes when it's filtered or sorted by favorites.
    private void OnFavoritesChanged(object? sender, EventArgs e)
    {
        if (_favoritesOnly || _sortKey == "Favorite") Refresh(inPlace: true);
    }

    // After tag edits the list is updated in place, so it keeps its scroll position and selection.
    private void OnLibraryChanged(object? sender, EventArgs e) => Refresh(inPlace: true);

    private void OnSearchChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>Selected songs in list order (not click order).</summary>
    public IReadOnlyList<Track> SelectedTracks
    {
        get
        {
            var sel = List.SelectedItems.Cast<Track>().ToHashSet();
            return _items.Where(sel.Contains).ToList();
        }
    }

    private void Refresh(bool inPlace = false)
    {
        var selectedIds = List.SelectedItems.Cast<Track>().Select(t => t.Id).ToHashSet();
        var all = LiveList.ReuseTracks(_items, App.Library.AllTracks);
        IEnumerable<Track> source = _favoritesOnly ? all.Where(App.Favorites.IsFavorite) : all;
        var items = Sort(LibraryFilter.Apply(source, App.MainWindow.SearchText)).ToList();
        _items = items;
        if (inPlace) LiveList.Update(_view, items, t => t.Id);
        else
        {
            _view = new ObservableCollection<Track>(items);
            List.ItemsSource = _view;
        }
        // Songs that were swapped for their edited version drop out of the selection; put them back.
        if (selectedIds.Count > 0)
        {
            var still = List.SelectedItems.Cast<Track>().Select(t => t.Id).ToHashSet();
            foreach (var t in items.Where(t => selectedIds.Contains(t.Id) && !still.Contains(t.Id)))
                List.SelectedItems.Add(t);
        }
        var emptyLibrary = App.Library.AllTracks.Count == 0 && !App.Library.IsScanning;
        EmptyState.Visibility = emptyLibrary ? Visibility.Visible : Visibility.Collapsed;
        int shown = items.Count;
        if (_favoritesOnly && _favView != "songs") shown = RefreshFavoriteGroups(all);
        NoFavorites.Visibility = _favoritesOnly && !emptyLibrary && shown == 0 && App.MainWindow.SearchText.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Favorites: albums and artists ----------

    private void FavoritesView_Click(object sender, RoutedEventArgs e) => ShowFavoritesView((string)((FrameworkElement)sender).Tag, refresh: true);

    /// <summary>Switches Favorites between songs, albums and artists, and remembers the choice.</summary>
    private void ShowFavoritesView(string view, bool refresh)
    {
        _favView = view;
        App.Settings.FavoritesView = view;
        FavSongsButton.IsChecked = view == "songs";
        FavAlbumsButton.IsChecked = view == "albums";
        FavArtistsButton.IsChecked = view == "artists";
        var songs = view == "songs";
        ColumnHeader.Visibility = List.Visibility = SortToggle.Visibility = songs ? Visibility.Visible : Visibility.Collapsed;
        FavAlbums.Visibility = view == "albums" ? Visibility.Visible : Visibility.Collapsed;
        FavArtists.Visibility = view == "artists" ? Visibility.Visible : Visibility.Collapsed;
        if (view != "albums") _favAlbumView.Clear();
        if (view != "artists") _favArtistView.Clear();
        (NoFavoritesTitle.Text, NoFavoritesHint.Text) = view switch
        {
            "albums" => ("No favorite albums yet", "Click the heart next to an album's Play and Shuffle buttons, here or in TorTunes on your device."),
            "artists" => ("No favorite artists yet", "Click the heart at the top of an artist on the Artists page, or in TorTunes on your device."),
            _ => ("No favorite songs yet", "Click the heart next to a song, here or in TorTunes on your device, to add it."),
        };
        if (refresh) Refresh();
    }

    /// <summary>Fills the albums or artists view from the (searched) library. Returns how many are shown.</summary>
    private int RefreshFavoriteGroups(IReadOnlyList<Track> all)
    {
        var tracks = LibraryFilter.Apply(all, App.MainWindow.SearchText);
        // Reuse unchanged album objects, so open album cards keep their covers and selection.
        _favAlbums = LiveList.ReuseAlbums(_favAlbums, Grouping.Albums(tracks));
        if (_favView == "albums")
        {
            var albums = _favAlbums.Where(a => App.Favorites.IsFavorite(Core.Data.FavoriteType.Album, a.Tracks[0].AlbumUid)).ToList();
            LiveList.Update(_favAlbumView, albums, a => a.Key);
            return albums.Count;
        }
        var artists = Grouping.Artists(_favAlbums)
            .Select(a => new FavoriteArtistRow(a, a.Albums[0].Tracks[0].ArtistUid))
            .Where(r => App.Favorites.IsFavorite(Core.Data.FavoriteType.Artist, r.Uid))
            .ToList();
        LiveList.Update(_favArtistView, artists, r => r.Uid);
        return artists.Count;
    }

    private static List<Track> TracksOf(Artist a) => a.Albums.SelectMany(al => al.Tracks).ToList();

    private void Drag_ItemsStarting(object sender, DragItemsStartingEventArgs e) => TrackDrag.Begin(e);

    private void FavArtists_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FavoriteArtistRow r) App.MainWindow.Reveal("artists", r.Artist.Name);
    }

    private void ArtistPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FavoriteArtistRow r) App.Player.PlayTracks(TracksOf(r.Artist));
    }

    private void ArtistShuffle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FavoriteArtistRow r)
            App.Player.PlayTracks(TracksOf(r.Artist).OrderBy(_ => Random.Shared.Next()).ToList());
    }

    private IEnumerable<Track> Sort(IEnumerable<Track> src)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<Track> o = _sortKey switch
        {
            "Title" => src.OrderBy(t => t.DisplayTitle, cmp),
            "Time" => src.OrderBy(t => t.DurationMs),
            "Album" => src.OrderBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
            "Genre" => src.OrderBy(t => t.Genre, cmp).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Album, cmp),
            "Year" => src.OrderBy(t => t.Year).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Album, cmp),
            "Format" => src.OrderBy(t => t.Codec).ThenBy(t => t.BitDepth).ThenBy(t => t.SampleRate),
            "Favorite" => src.OrderBy(t => App.Favorites.IsFavorite(t) ? 0 : 1).ThenBy(t => t.GroupArtist, cmp).ThenBy(t => t.Year)
                .ThenBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
            _ => src.OrderBy(t => t.GroupArtist, cmp).ThenBy(t => t.Year).ThenBy(t => t.Album, cmp).ThenBy(t => t.DiscNo).ThenBy(t => t.TrackNo),
        };
        var list = o.ToList();
        if (_sortDesc) list.Reverse();
        return list;
    }

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        var key = (string)((Button)sender).Tag;
        if (key == _sortKey) _sortDesc = !_sortDesc;
        else { _sortKey = key; _sortDesc = false; }
        SortToggle.Descending = _sortDesc;
        App.Settings.SetSortDescending("songs", _sortDesc);
        Refresh();
    }

    /// <summary>The A–Z / Z–A button: flips the order of the column the list is sorted by.</summary>
    private void Sort_Changed(object? sender, EventArgs e)
    {
        _sortDesc = SortToggle.Descending;
        Refresh();
    }

    private void List_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Track t)
        {
            var i = _items.IndexOf(t);
            if (i >= 0) App.Player.PlayTracks(_items, i);
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e) => await FolderActions.AddLibraryFolderAsync(XamlRoot);

    private void List_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && SelectedTracks.Count > 0)
        {
            PlayFromSelection(SelectedTracks);
            e.Handled = true;
        }
    }

    // ---------- drop an image onto selected songs (or the song under the pointer) ----------

    private void List_DragOver(object sender, DragEventArgs e)
    {
        if (!CoverDrop.CanAccept(e.DataView)) return;
        var targets = DropTargets(e);
        if (targets.Count == 0) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = targets.Count == 1 ? $"Set cover for \"{targets[0].DisplayTitle}\"" : $"Set cover for {targets.Count} songs";
    }

    private async void List_Drop(object sender, DragEventArgs e)
    {
        var targets = DropTargets(e);
        if (targets.Count == 0) return;
        var def = e.GetDeferral();
        try
        {
            var bytes = await CoverDrop.ReadImageAsync(e.DataView);
            if (bytes != null) await CoverDrop.ApplyAsync(XamlRoot, targets, bytes);
        }
        finally { def.Complete(); }
    }

    /// <summary>Dropping onto a selected row affects the whole selection; onto any other row, just that song.</summary>
    private IReadOnlyList<Track> DropTargets(DragEventArgs e)
    {
        var hit = (e.OriginalSource as FrameworkElement)?.DataContext as Track;
        var sel = SelectedTracks;
        if (hit == null) return sel;
        return sel.Contains(hit) ? sel : [hit];
    }
}
