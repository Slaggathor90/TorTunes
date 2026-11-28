using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Views;

public sealed partial class ArtistsPage : Page
{
    private string? _selectedName;

    public ArtistsPage()
    {
        InitializeComponent();
        ArtistList.ContextFlyout = TrackMenu.Build(() => (ArtistList.SelectedItem as Artist)?.Albums.SelectMany(a => a.Tracks).ToList() ?? []);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        if (e.Parameter is string name) _selectedName = name;
        Reload();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Reload();

    private void Reload()
    {
        var query = App.MainWindow.SearchText;
        var albums = Grouping.Albums(App.Library.AllTracks);
        if (!string.IsNullOrWhiteSpace(query))
            albums = albums.Where(a => LibraryFilter.Apply(a.Tracks, query).Any()).ToList();
        var artists = Grouping.Artists(albums);
        ArtistList.ItemsSource = artists;
        var sel = artists.FirstOrDefault(a => string.Equals(a.Name, _selectedName, StringComparison.CurrentCultureIgnoreCase)) ?? artists.FirstOrDefault();
        ArtistList.SelectedItem = sel;
        if (sel != null) ArtistList.ScrollIntoView(sel);
        Show(sel);
    }

    private void ArtistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ArtistList.SelectedItem is Artist a)
        {
            _selectedName = a.Name;
            Show(a);
        }
    }

    private void Show(Artist? a)
    {
        ArtistName.Text = a?.Name ?? "";
        AlbumList.ItemsSource = a?.Albums;
        PlayAllButton.Visibility = ShuffleAllButton.Visibility = a == null ? Visibility.Collapsed : Visibility.Visible;
        Scroller.ChangeView(null, 0, null, true);
    }

    private List<Core.Models.Track> SelectedTracks() =>
        (ArtistList.SelectedItem as Artist)?.Albums.SelectMany(a => a.Tracks).ToList() ?? [];

    private void PlayAll_Click(object sender, RoutedEventArgs e) => App.Player.PlayTracks(SelectedTracks());

    private void ShuffleAll_Click(object sender, RoutedEventArgs e) =>
        App.Player.PlayTracks(SelectedTracks().OrderBy(_ => Random.Shared.Next()).ToList());

    private void ArtistList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e) =>
        App.Player.PlayTracks(SelectedTracks());
}
