using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.App.Controls;

/// <summary>An album's cover, info and track list. Used when an album is expanded and on the Artists page.</summary>
public sealed partial class AlbumDetail : UserControl
{
    private Album? _album;
    private bool _syncingSelection;

    private readonly Microsoft.UI.Xaml.Media.Brush _normalBackground;
    private readonly Microsoft.UI.Xaml.Media.Brush _normalLine;
    private CoverTint? _tint;

    public AlbumDetail()
    {
        InitializeComponent();
        _normalBackground = Root.Background;
        _normalLine = Root.BorderBrush;
        ActualThemeChanged += (_, _) => CoverTints.Apply(Root, _tint, _normalBackground, _normalLine);
        DataContextChanged += (_, _) => Bind(DataContext as Album);
        TrackMenu.Attach(ListA, SelectedOrAll);
        TrackMenu.Attach(ListB, SelectedOrAll);
        MoreButton.Flyout = TrackMenu.Build(() => _album?.Tracks ?? [], isAlbum: true);
    }

    public Album? Album => _album;

    private bool _oneColumn;

    /// <summary>
    /// For the gallery, which shows the cover big next to this: no cover here and the songs in one column.
    /// </summary>
    public bool Compact
    {
        get => _oneColumn;
        set
        {
            _oneColumn = value;
            CoverBorder.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Root.ColumnSpacing = value ? 0 : 28;
        }
    }

    private async void Bind(Album? album)
    {
        if (ReferenceEquals(album, _album)) return;
        var sameCover = AlbumTile.SameCover(_album, album);
        _album = album;
        if (!sameCover)
        {
            CoverImage.Source = null; // keep the picture when only the tags changed
            _tint = null;
            CoverTints.Apply(Root, null, _normalBackground, _normalLine);
        }
        if (album == null) return;

        TitleText.Text = album.Title;
        ArtistText.Text = album.Artist;
        AlbumHeart.Uid = album.Tracks.Count > 0 ? album.Tracks[0].AlbumUid : "";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(album.Genre)) parts.Add(album.Genre);
        if (album.Year > 0) parts.Add(album.Year.ToString());
        parts.Add($"{album.Tracks.Count} {(album.Tracks.Count == 1 ? "song" : "songs")}, {Format.Time(album.DurationMs)}");
        if (Track.QualitySummary(album.Tracks) is { Length: > 0 } quality) parts.Add(quality);
        MetaText.Text = string.Join(" · ", parts);

        // iTunes-style: long albums are split over two columns.
        var tracks = album.Tracks;
        if (tracks.Count > 8 && !_oneColumn)
        {
            int half = (tracks.Count + 1) / 2;
            ListA.ItemsSource = tracks.Take(half).ToList();
            ListB.ItemsSource = tracks.Skip(half).ToList();
            ListB.Visibility = Visibility.Visible;
            SecondColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            ListA.ItemsSource = tracks.ToList();
            ListB.ItemsSource = null;
            ListB.Visibility = Visibility.Collapsed;
            SecondColumn.Width = new GridLength(0);
        }

        if (sameCover) return;
        var src = await CoverLoader.LoadAsync(album.CoverTrack, 480);
        if (ReferenceEquals(_album, album)) CoverImage.Source = src;
        var tint = await CoverTints.GetAsync(album.CoverTrack);
        if (!ReferenceEquals(_album, album)) return; // recycled for another album meanwhile
        _tint = tint;
        CoverTints.Apply(Root, tint, _normalBackground, _normalLine);
    }

    private IReadOnlyList<Track> SelectedOrAll()
    {
        var picked = ListA.SelectedItems.Concat(ListB.SelectedItems).Cast<Track>().ToHashSet();
        var sel = (_album?.Tracks ?? []).Where(picked.Contains).ToList();
        return sel.Count > 0 ? sel : _album?.Tracks ?? [];
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // One selection across both columns: clicking in one clears the other (unless extending with Ctrl/Shift).
        if (_syncingSelection || e.AddedItems.Count == 0) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl || shift) return;
        _syncingSelection = true;
        (ReferenceEquals(sender, ListA) ? ListB : ListA).SelectedItems.Clear();
        _syncingSelection = false;
    }

    private void List_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (_album == null || (e.OriginalSource as FrameworkElement)?.DataContext is not Track t) return;
        var tracks = _album.Tracks.ToList();
        App.Player.PlayTracks(tracks, tracks.IndexOf(t));
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_album != null) App.Player.PlayTracks(_album.Tracks.ToList());
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_album == null) return;
        var shuffled = _album.Tracks.OrderBy(_ => Random.Shared.Next()).ToList();
        App.Player.PlayTracks(shuffled);
    }

    // ---------- drop an image on the big cover ----------

    private void Cover_DragOver(object sender, DragEventArgs e)
    {
        if (_album != null && CoverDrop.CanAccept(e.DataView))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Set as album cover";
            CoverBorder.BorderThickness = new Thickness(3);
        }
    }

    private void Cover_DragStarting(UIElement sender, DragStartingEventArgs e) => TrackDrag.Begin(e, _album);

    private void Cover_DragLeave(object sender, DragEventArgs e) => CoverBorder.BorderThickness = new Thickness(0);

    private async void Cover_Drop(object sender, DragEventArgs e)
    {
        CoverBorder.BorderThickness = new Thickness(0);
        if (_album == null) return;
        var def = e.GetDeferral();
        try
        {
            var bytes = await CoverDrop.ReadImageAsync(e.DataView);
            if (bytes != null) await CoverDrop.ApplyAsync(XamlRoot, _album.Tracks, bytes);
        }
        finally { def.Complete(); }
    }
}
