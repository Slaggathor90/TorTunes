using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.App.Views;

public sealed partial class PlaylistPage : Page, ITrackSelectionSource
{
    private Playlist _playlist = null!;
    private readonly ObservableCollection<Track> _items = [];
    private bool _reloading;

    public PlaylistPage()
    {
        InitializeComponent();
        List.ItemsSource = _items;
        TrackMenu.Attach(List, () => SelectedTracks, PlayFrom);
        // Songs, albums, artists and genres dragged in from the library are added at the end. Listen even where the
        // list handled the drag itself (it does its own for reordering).
        AllowDrop = true;
        AddHandler(DragOverEvent, new DragEventHandler((_, e) => TrackDrag.Highlight(List, TrackDrag.Over(e, $"Add to {_playlist.Name}"))), handledEventsToo: true);
        AddHandler(DragLeaveEvent, new DragEventHandler((_, _) => TrackDrag.Highlight(List, false)), handledEventsToo: true);
        AddHandler(DropEvent, new DragEventHandler((_, e) =>
        {
            TrackDrag.Highlight(List, false);
            if (TrackDrag.Dropped(e) is { Count: > 0 } tracks) _ = PlaylistActions.Add(_playlist, tracks);
        }), handledEventsToo: true);
    }

    public IReadOnlyList<Track> SelectedTracks
    {
        get
        {
            var sel = List.SelectedItems.Cast<Track>().ToHashSet();
            return _items.Where(sel.Contains).ToList();
        }
    }

    /// <summary>The playlist currently shown (TrackMenu adds "Remove from playlist" for it).</summary>
    public static PlaylistPage? Current { get; private set; }
    public long PlaylistId => _playlist.Id;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var p = App.Library.Playlists.Get((long)e.Parameter);
        if (p == null) { App.MainWindow.NavigateTo("albums"); return; }
        _playlist = p;
        Current = this;
        App.Library.Changed += OnChanged;
        App.Library.Playlists.Changed += OnChanged;
        Reload();
        if (App.MainWindow.PendingReveal is { } reveal && _items.FirstOrDefault(t => t.Id == reveal.TrackId) is { } target)
        {
            // Opened from the player bar: select the playing song and scroll to it
            List.SelectedItem = target;
            DispatcherQueue.TryEnqueue(() => List.ScrollIntoView(target, ScrollIntoViewAlignment.Leading));
        }
        KeyboardFocus.FocusList(List);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (Current == this) Current = null;
        App.Library.Changed -= OnChanged;
        App.Library.Playlists.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(Reload);

    private async void Reload()
    {
        if (_reloading) return;
        var p = App.Library.Playlists.Get(_playlist.Id);
        if (p == null) return;
        _playlist = p;
        var byId = App.Library.AllTracks.ToDictionary(t => t.Id);
        var tracks = App.Library.Playlists.GetTracks(p.Id, byId);
        if (tracks.Select(t => t.Id).SequenceEqual(_items.Select(t => t.Id)))
        {
            // Same songs in the same order (e.g. after a tag edit): swap only the edited ones, in place, so the list
            // keeps its scroll position and selection.
            for (int i = 0; i < tracks.Count; i++)
            {
                if (LiveList.SameTrack(_items[i], tracks[i])) continue;
                var wasSelected = List.SelectedItems.Contains(_items[i]);
                _items[i] = tracks[i];
                if (wasSelected) List.SelectedItems.Add(tracks[i]);
            }
            tracks = _items.ToList();
        }
        else
        {
            _items.Clear();
            foreach (var t in tracks) _items.Add(t);
        }
        NameText.Text = p.Name;
        var ms = tracks.Sum(t => t.DurationMs);
        InfoText.Text = $"{tracks.Count} {(tracks.Count == 1 ? "song" : "songs")}, {Format.Time(ms)}";
        EmptyState.Visibility = tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var first = tracks.FirstOrDefault(t => t.HasCover);
        Cover.Source = first == null ? null : await CoverLoader.LoadAsync(first, 200);
    }

    private void Save()
    {
        _reloading = true;
        try { App.Library.Playlists.SetItems(_playlist.Id, _items.Select(t => t.Id).ToList()); }
        finally { _reloading = false; }
        Reload();
    }

    public void Remove(IReadOnlyList<Track> tracks)
    {
        foreach (var t in tracks) _items.Remove(t);
        Save();
    }

    private void PlayFrom(IReadOnlyList<Track> sel)
    {
        var start = sel.Count == 1 ? _items.IndexOf(sel[0]) : -1;
        if (start >= 0) App.Player.PlayTracks(_items.ToList(), start);
        else App.Player.PlayTracks(sel);
    }

    private void List_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => Save();

    private void List_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is Track t)
            App.Player.PlayTracks(_items.ToList(), _items.IndexOf(t));
    }

    private void List_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete && List.SelectedItems.Count > 0)
        {
            Remove(SelectedTracks);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Enter && List.SelectedItems.Count > 0)
        {
            PlayFrom(SelectedTracks);
            e.Handled = true;
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e) => App.Player.PlayTracks(_items.ToList());

    private void Shuffle_Click(object sender, RoutedEventArgs e) =>
        App.Player.PlayTracks(_items.OrderBy(_ => Random.Shared.Next()).ToList());

    // ---------- rename ----------

    private void Name_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => StartRename();
    private void Rename_Click(object sender, RoutedEventArgs e) => StartRename();

    private void StartRename()
    {
        NameBox.Text = _playlist.Name;
        NameText.Visibility = Visibility.Collapsed;
        NameBox.Visibility = Visibility.Visible;
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
    }

    private void EndRename(bool commit)
    {
        if (NameBox.Visibility != Visibility.Visible) return;
        NameBox.Visibility = Visibility.Collapsed;
        NameText.Visibility = Visibility.Visible;
        var name = NameBox.Text.Trim();
        if (commit && name.Length > 0 && name != _playlist.Name) App.Library.Playlists.Rename(_playlist.Id, name);
    }

    private void NameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { EndRename(true); e.Handled = true; }
        else if (e.Key == Windows.System.VirtualKey.Escape) { EndRename(false); e.Handled = true; }
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => EndRename(true);

    // ---------- export / delete ----------

    private async void Export_Click(object sender, RoutedEventArgs e) => await PlaylistActions.ExportAsync(_playlist);

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!await FolderActions.ConfirmAsync(XamlRoot, $"Delete \"{_playlist.Name}\"?",
                "The playlist is removed. The songs stay in your library.", "Delete"))
            return;
        App.Library.Playlists.Delete(_playlist.Id);
        App.MainWindow.NavigateTo("albums");
    }
}
