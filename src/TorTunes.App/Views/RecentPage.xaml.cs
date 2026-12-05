using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Views;

/// <summary>The most recently added albums, newest first, under Today / Yesterday / This Week / This Month / month headings.</summary>
public sealed partial class RecentPage : Page
{
    private const int MaxAlbums = 50;
    private List<Album> _knownAlbums = [];
    private List<AlbumSection> _sections = [];

    public RecentPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Library.Changed += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        Reload();
        if (App.MainWindow.PendingReveal is { } reveal) PlaySources.BringAlbumIntoView(this, reveal.AlbumKey);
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
        // Reuse album objects that didn't change, so the album views stay put after tag edits.
        var all = LiveList.ReuseAlbums(_knownAlbums, Grouping.Albums(App.Library.AllTracks));
        _knownAlbums = all;
        var albums = string.IsNullOrWhiteSpace(query) ? all : all.Where(a => LibraryFilter.Apply(a.Tracks, query).Any()).ToList();
        var sections = Grouping.RecentlyAdded(albums, DateTime.Now, MaxAlbums);

        // Only rebuild when something visible changed (rebuilding resets the album views).
        var same = sections.Count == _sections.Count && sections.Zip(_sections).All(p =>
            p.First.Title == p.Second.Title && p.First.Albums.Count == p.Second.Albums.Count &&
            p.First.Albums.Zip(p.Second.Albums).All(a => ReferenceEquals(a.First, a.Second)));
        if (!same)
        {
            _sections = sections;
            SectionList.ItemsSource = sections;
        }
        EmptyText.Text = string.IsNullOrWhiteSpace(query) ? "Nothing added yet." : "No recently added albums match the search.";
        EmptyText.Visibility = sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
