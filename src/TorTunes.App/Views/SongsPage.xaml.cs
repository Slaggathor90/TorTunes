using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Models;

namespace TorTunes.App.Views;

public sealed partial class SongsPage : Page
{
    private string _sortKey = "Artist";
    private bool _sortDesc;

    private List<Track> _items = [];

    public SongsPage()
    {
        InitializeComponent();
        List.ContextFlyout = TrackMenu.Build(() => SelectedTracks, PlayFromSelection);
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

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnLibraryChanged;
        App.MainWindow.SearchChanged += OnLibraryChanged;
        Refresh();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnLibraryChanged;
        App.MainWindow.SearchChanged -= OnLibraryChanged;
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => Refresh();

    public IReadOnlyList<Track> SelectedTracks => List.SelectedItems.Cast<Track>().ToList();

    private void Refresh()
    {
        var selectedIds = List.SelectedItems.Cast<Track>().Select(t => t.Id).ToHashSet();
        var items = Sort(LibraryFilter.Apply(App.Library.AllTracks, App.MainWindow.SearchText)).ToList();
        _items = items;
        List.ItemsSource = items;
        if (selectedIds.Count > 0)
            foreach (var t in items.Where(t => selectedIds.Contains(t.Id)))
                List.SelectedItems.Add(t);
        EmptyState.Visibility = App.Library.AllTracks.Count == 0 && !App.Library.IsScanning ? Visibility.Visible : Visibility.Collapsed;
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
}
