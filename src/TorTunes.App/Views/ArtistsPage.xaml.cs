using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Views;

public sealed partial class ArtistsPage : Page, IPlaySourcePage
{
    public string? PlaySourceDetail => _shownName;

    private string? _selectedName;
    private string? _shownName;
    private bool _reloading;
    private List<Album> _allAlbums = [];
    // Updated in place (see LiveList), so tag edits don't make the lists blink or jump to the top.
    private readonly ObservableCollection<Artist> _artists = [];
    private readonly ObservableCollection<Album> _shownAlbums = [];

    public ArtistsPage()
    {
        InitializeComponent();
        ArtistList.ItemsSource = _artists;
        AlbumList.ItemsSource = _shownAlbums;
        TrackMenu.Attach(ArtistList,() => (ArtistList.SelectedItem as Artist)?.Albums.SelectMany(a => a.Tracks).ToList() ?? []);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        if (e.Parameter is string name) _selectedName = name;
        Reload();
        if (App.MainWindow.PendingReveal is { } reveal) PlayNav.BringAlbumIntoView(this, reveal.AlbumKey);
        KeyboardFocus.FocusList(ArtistList);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
    }

    private void Drag_ItemsStarting(object sender, DragItemsStartingEventArgs e) => TrackDrag.Begin(e);

    private void OnChanged(object? sender, EventArgs e) => Reload();

    private void Sort_Changed(object? sender, EventArgs e) => Reload();

    /// <summary>Random artist: selects it, scrolls the list to it and shows its albums from the top. Never plays anything.</summary>
    private void Random_Click(object sender, RoutedEventArgs e)
    {
        var key = RandomPickers.Artists.Pick(_artists.Select(a => a.Name).ToList(), (ArtistList.SelectedItem as Artist)?.Name);
        var artist = _artists.FirstOrDefault(a => a.Name == key);
        if (artist == null) return;
        ArtistList.SelectedItem = artist;
        ArtistList.ScrollIntoView(artist);
    }

    private void Reload()
    {
        var query = App.MainWindow.SearchText;
        var all = LiveList.ReuseAlbums(_allAlbums, Grouping.Albums(App.Library.AllTracks));
        _allAlbums = all;
        var albums = PageRules.MatchingAlbums(all, query);
        var artists = LiveList.Reuse(_artists, SortToggle.Apply(Grouping.Artists(albums)), a => a.Name,
            (o, n) => o.Albums.Count == n.Albums.Count && o.Albums.Zip(n.Albums).All(p => ReferenceEquals(p.First, p.Second)));

        _reloading = true;
        try
        {
            LiveList.Update(_artists, artists, a => a.Name);
            RandomToggle.IsEnabled = artists.Count > 0;
            var sel = artists.FirstOrDefault(a => string.Equals(a.Name, _selectedName, StringComparison.CurrentCultureIgnoreCase)) ?? artists.FirstOrDefault();
            if (!ReferenceEquals(ArtistList.SelectedItem, sel)) ArtistList.SelectedItem = sel;
            // Same artist as before (e.g. after a tag edit): keep the scroll position; a different one starts at the top.
            var sameArtist = sel != null && sel.Name == _shownName;
            if (sel != null && !sameArtist) ArtistList.ScrollIntoView(sel);
            Show(sel, resetScroll: !sameArtist);
        }
        finally { _reloading = false; }
    }

    private void ArtistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_reloading) return;
        if (ArtistList.SelectedItem is Artist a)
        {
            _selectedName = a.Name;
            Show(a, resetScroll: true);
        }
    }

    private void Show(Artist? a, bool resetScroll)
    {
        _shownName = a?.Name;
        ArtistName.Text = a?.Name ?? "";
        ArtistHeart.Uid = a?.Albums.SelectMany(al => al.Tracks).FirstOrDefault()?.ArtistUid ?? "";
        LiveList.Update(_shownAlbums, YearToggle.Apply(a?.Albums ?? []), x => x.Key);
        YearToggle.Visibility = PlayAllButton.Visibility = ShuffleAllButton.Visibility = MoreButton.Visibility = a == null ? Visibility.Collapsed : Visibility.Visible;
        if (resetScroll) Scroller.ChangeView(null, 0, null, true);
    }

    private List<Core.Models.Track> SelectedTracks() =>
        ArtistList.SelectedItem is Artist ? _shownAlbums.SelectMany(a => a.Tracks).ToList() : [];

    private void PlayAll_Click(object sender, RoutedEventArgs e) => App.Player.PlayTracks(SelectedTracks());

    private void ShuffleAll_Click(object sender, RoutedEventArgs e) =>
        App.Player.PlayTracks(PageRules.Shuffled(SelectedTracks()));

    private void ArtistList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e) =>
        App.Player.PlayTracks(SelectedTracks());

    private async void EditArtist_Click(object sender, RoutedEventArgs e)
    {
        if (ArtistList.SelectedItem is not Artist a) return;
        await TagActions.EditArtistAsync(XamlRoot, a.Name, AllTracksOf(a), name => _selectedName = name);
    }

    private async void EditAlbums_Click(object sender, RoutedEventArgs e)
    {
        if (ArtistList.SelectedItem is not Artist a) return;
        await TagActions.EditAlbumsAsync(XamlRoot, a.Name, AllTracksOf(a));
    }

    /// <summary>Every song by the artist, not just those matching the search.</summary>
    private List<Core.Models.Track> AllTracksOf(Artist a) =>
        _allAlbums.Where(x => string.Equals(x.Artist, a.Name, StringComparison.CurrentCultureIgnoreCase)).SelectMany(x => x.Tracks).ToList();
}
