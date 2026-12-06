using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Views;

/// <summary>Genres down the left; the albums with songs in the selected genre on the right (only those songs).</summary>
public sealed partial class GenresPage : Page, IPlaySourcePage
{
    public string? PlaySourceDetail => _shownName;

    private string? _selectedName;
    private string? _shownName;
    private bool _reloading;
    private List<Album> _knownAlbums = [];
    // Updated in place (see LiveList), so tag edits don't make the lists blink or jump to the top.
    private readonly ObservableCollection<Genre> _genres = [];
    private readonly ObservableCollection<Album> _shownAlbums = [];

    public GenresPage()
    {
        InitializeComponent();
        GenreList.ItemsSource = _genres;
        AlbumList.ItemsSource = _shownAlbums;
        GenreList.ContextFlyout = TrackMenu.Build(SelectedTracks);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        if (e.Parameter is string name) _selectedName = name;
        Reload();
        if (App.MainWindow.PendingReveal is { } reveal) PlaySources.BringAlbumIntoView(this, reveal.AlbumKey);
        KeyboardFocus.FocusList(GenreList);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Reload();

    private void Sort_Changed(object? sender, EventArgs e) => Reload();

    private void Reload()
    {
        var query = App.MainWindow.SearchText;
        IEnumerable<Core.Models.Track> tracks = string.IsNullOrWhiteSpace(query) ? App.Library.AllTracks : LibraryFilter.Apply(App.Library.AllTracks, query);
        var fresh = Grouping.Genres(tracks);
        if (SortToggle.Descending) // Z to A, still with "No genre" last
            fresh = fresh.Where(g => g.Name != Grouping.NoGenre).Reverse().Concat(fresh.Where(g => g.Name == Grouping.NoGenre)).ToList();

        // Reuse album objects that didn't change, so the album views on the right stay put.
        // (An album can be in several genres with different songs, so match by position, not by key.)
        var albums = LiveList.ReuseAlbums(_knownAlbums, fresh.SelectMany(g => g.Albums));
        _knownAlbums = albums;
        var regrouped = new List<Genre>();
        int next = 0;
        foreach (var g in fresh)
        {
            regrouped.Add(new Genre { Name = g.Name, Albums = albums.GetRange(next, g.Albums.Count) });
            next += g.Albums.Count;
        }
        fresh = regrouped;
        var genres = LiveList.Reuse(_genres, fresh, g => g.Name,
            (o, n) => o.Albums.Count == n.Albums.Count && o.Albums.Zip(n.Albums).All(p => ReferenceEquals(p.First, p.Second)));

        _reloading = true;
        try
        {
            LiveList.Update(_genres, genres, g => g.Name);
            var sel = genres.FirstOrDefault(g => string.Equals(g.Name, _selectedName, StringComparison.CurrentCultureIgnoreCase)) ?? genres.FirstOrDefault();
            if (!ReferenceEquals(GenreList.SelectedItem, sel)) GenreList.SelectedItem = sel;
            // Same genre as before (e.g. after a tag edit): keep the scroll position; a different one starts at the top.
            var same = sel != null && sel.Name == _shownName;
            if (sel != null && !same) GenreList.ScrollIntoView(sel);
            Show(sel, resetScroll: !same);
        }
        finally { _reloading = false; }
    }

    private void GenreList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_reloading) return;
        if (GenreList.SelectedItem is Genre g)
        {
            _selectedName = g.Name;
            Show(g, resetScroll: true);
        }
    }

    private void Show(Genre? g, bool resetScroll)
    {
        _shownName = g?.Name;
        GenreName.Text = g?.Name ?? "";
        LiveList.Update(_shownAlbums, g?.Albums ?? [], x => x.Key);
        PlayAllButton.Visibility = ShuffleAllButton.Visibility = g == null ? Visibility.Collapsed : Visibility.Visible;
        if (resetScroll) Scroller.ChangeView(null, 0, null, true);
    }

    private void Drag_ItemsStarting(object sender, DragItemsStartingEventArgs e) => TrackDrag.Begin(e);

    private List<Core.Models.Track> SelectedTracks() =>
        (GenreList.SelectedItem as Genre)?.Albums.SelectMany(a => a.Tracks).ToList() ?? [];

    private void PlayAll_Click(object sender, RoutedEventArgs e) => App.Player.PlayTracks(SelectedTracks());

    private void ShuffleAll_Click(object sender, RoutedEventArgs e) =>
        App.Player.PlayTracks(SelectedTracks().OrderBy(_ => Random.Shared.Next()).ToList());

    private void GenreList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e) =>
        App.Player.PlayTracks(SelectedTracks());
}
