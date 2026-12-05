using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TorTunes.App.Services;
using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.App.Views;

/// <summary>A song in Recently Played / Most Played, with its "last played" or "plays" text.</summary>
public sealed record HistoryRow(Track Track, string Extra);

/// <summary>
/// Recently Played (the last 100 songs started, newest first, even ones skipped straight away) or Most Played
/// (the 100 songs with the most plays; a play counts after half the song or 2 minutes). Parameter: "played" or "mostplayed".
/// </summary>
public sealed partial class PlayHistoryPage : Page, ITrackSelectionSource
{
    private bool _most;
    private List<Track> _knownTracks = [];
    private List<HistoryRow> _rows = [];
    private readonly ObservableCollection<HistoryRow> _view = [];

    public PlayHistoryPage()
    {
        InitializeComponent();
        List.ItemsSource = _view;
        TrackMenu.Attach(List, () => SelectedTracks, PlayFromSelection);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _most = e.Parameter as string == "mostplayed";
        TitleText.Text = _most ? "Most Played" : "Recently Played";
        ExtraHeader.Text = _most ? "Plays" : "Last played";
        EmptyIcon.Glyph = _most ? "" : "";
        App.Library.Changed += OnChanged;
        App.Library.PlaysChanged += OnChanged;
        App.MainWindow.SearchChanged += OnChanged;
        Refresh();
        if (App.MainWindow.PendingReveal is { } reveal && _view.FirstOrDefault(r => r.Track.Id == reveal.TrackId) is { } row)
        {
            // Opened from the player bar: select the playing song and scroll to it
            List.SelectedItem = row;
            DispatcherQueue.TryEnqueue(() => List.ScrollIntoView(row, ScrollIntoViewAlignment.Leading));
        }
        KeyboardFocus.FocusList(List);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.Library.Changed -= OnChanged;
        App.Library.PlaysChanged -= OnChanged;
        App.MainWindow.SearchChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    public IReadOnlyList<Track> SelectedTracks
    {
        get
        {
            var sel = List.SelectedItems.Cast<HistoryRow>().ToHashSet();
            return _rows.Where(sel.Contains).Select(r => r.Track).ToList();
        }
    }

    private List<Track> Tracks => _rows.Select(r => r.Track).ToList();

    private void Refresh()
    {
        var stats = _most ? App.Library.History.MostPlayed() : App.Library.History.RecentlyPlayed();
        // Reuse unchanged song objects (and rows), so the list keeps its place and selection.
        _knownTracks = LiveList.ReuseTracks(_knownTracks, App.Library.AllTracks);
        var byId = _knownTracks.ToDictionary(t => t.Id);
        var query = App.MainWindow.SearchText;
        var matching = LibraryFilter.Apply(stats.Where(s => byId.ContainsKey(s.TrackId)).Select(s => byId[s.TrackId]), query)
            .Select(t => t.Id).ToHashSet();
        var oldRows = _rows.ToDictionary(r => r.Track.Id);
        var now = DateTime.Now;
        _rows = stats.Where(s => matching.Contains(s.TrackId)).Select(s =>
        {
            var row = new HistoryRow(byId[s.TrackId], _most ? Plays(s.Plays) : WhenPlayed(s.LastPlayedUtc.ToLocalTime(), now));
            return oldRows.TryGetValue(s.TrackId, out var old) && old == row ? old : row;
        }).ToList();
        LiveList.Update(_view, _rows, r => r.Track.Id);

        CountText.Text = _rows.Count > 0 ? $"{_rows.Count} songs" : "";
        var searching = !string.IsNullOrWhiteSpace(query);
        EmptyText.Text = searching ? "No played songs match the search" : "Nothing played yet";
        EmptyHint.Text = searching ? "" : _most
            ? "A song counts once you've listened to half of it, or 2 minutes."
            : "Songs show up here as soon as they start playing.";
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Plays(int n) => n == 1 ? "1 play" : $"{n} plays";

    /// <summary>"Today 21:14", "Yesterday 08:02", "Monday 19:30" (this week), else "28 Nov 2026".</summary>
    public static string WhenPlayed(DateTime local, DateTime now)
    {
        var days = (now.Date - local.Date).Days;
        var time = local.ToString("t");
        return days switch
        {
            <= 0 => $"Today {time}",
            1 => $"Yesterday {time}",
            < 7 => $"{local:dddd} {time}",
            _ => local.ToString("d MMM yyyy"),
        };
    }

    /// <summary>"Play" on a selection: one song plays the list from there; several play just those.</summary>
    private void PlayFromSelection(IReadOnlyList<Track> sel)
    {
        var tracks = Tracks;
        if (sel.Count == 1 && tracks.IndexOf(sel[0]) is var i and >= 0) { App.Player.PlayTracks(tracks, i); return; }
        App.Player.PlayTracks(sel);
    }

    private void List_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is HistoryRow r) PlayFromSelection([r.Track]);
    }

    private void List_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && SelectedTracks.Count > 0)
        {
            PlayFromSelection(SelectedTracks);
            e.Handled = true;
        }
    }

    /// <summary>Right-clicking a row that isn't selected selects it first (runs before the song menu opens).</summary>
    private void List_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is HistoryRow r && !List.SelectedItems.Contains(r))
        {
            List.SelectedItems.Clear();
            List.SelectedItems.Add(r);
        }
    }
}
