using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>
/// Tag editing album by album: a list of albums on the left, the <see cref="TagEditorPanel"/> on the right and a
/// Look Up Online button. Edits are only collected here (per song, by path); the owner decides what to do with them:
/// Import writes them into the new copies, Edit Album Tags saves them to the library files.
/// Look Up Online is its own dialog, so the owner hides its dialog when <see cref="LookUpClicked"/> fires, runs the
/// lookup on <see cref="CurrentTracks"/> and hands the results to <see cref="UseLookup"/>.
/// </summary>
public sealed partial class AlbumTagsPanel : UserControl
{
    /// <summary>One album and the tag edits collected for its songs so far.</summary>
    private sealed class AlbumGroup(List<Track> sources)
    {
        public List<Track> Sources { get; } = sources;
        public Dictionary<string, TagChanges> Edits { get; } = [];   // by path key
        public bool Edited => Edits.Count > 0;

        /// <summary>The songs as they'll look once the edits are written.</summary>
        public List<Track> Current => Sources.Select(t => Edits.TryGetValue(PathUtil.Key(t.Path), out var c) ? c.ApplyTo(t) : t).ToList();

        /// <summary>New art every song will get, if they all get the same.</summary>
        public byte[]? PendingCover
        {
            get
            {
                var covers = Sources.Select(t => Edits.TryGetValue(PathUtil.Key(t.Path), out var c) ? c.Cover : null).Distinct().ToList();
                return covers.Count == 1 ? covers[0] : null;
            }
        }

        public void Add(Track t, TagChanges changes)
        {
            var key = PathUtil.Key(t.Path);
            var merged = Edits.TryGetValue(key, out var old) ? old.MergedWith(changes) : changes;
            if (merged.IsEmpty) Edits.Remove(key);
            else Edits[key] = merged;
        }
    }

    private readonly ListView _albumList = new() { Width = 200, SelectionMode = ListViewSelectionMode.Single };
    private readonly TagEditorPanel _editor = new();
    private readonly SongListPanel _songs = new();
    private readonly TextBlock _note = new() { FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private List<AlbumGroup> _albums = [];
    private int _album = -1;
    private bool _suppressAlbumChange;
    private bool _lookupFolderCover;

    /// <summary>Look Up Online was pressed (the current album's edits are already saved).</summary>
    public event Action? LookUpClicked;

    /// <summary>Small text next to the Look Up Online button.</summary>
    public string Note { get => _note.Text; set => _note.Text = value; }

    /// <summary>
    /// Import only: songs get tick boxes and albums can be removed (right-click, or Delete), to leave them out.
    /// Set before <see cref="Load"/>.
    /// </summary>
    public bool Selectable { get; init; }

    /// <summary>Songs unticked in the song list (by path key). Removed albums are gone from the list altogether.</summary>
    private readonly HashSet<string> _unticked = [];

    /// <summary>A song was ticked or unticked, or an album removed (see <see cref="IncludedTracks"/>).</summary>
    public event Action? SelectionChanged;

    /// <summary>The songs still chosen: every song of the albums left, minus unticked ones.</summary>
    public List<Track> IncludedTracks => _albums.SelectMany(a => a.Sources).Where(IsIncluded).ToList();

    private bool IsIncluded(Track t) => !_unticked.Contains(PathUtil.Key(t.Path));

    public int AlbumCount => _albums.Count;
    public bool HasEdits => _albums.Any(a => a.Edited);
    public bool WriteFolderCover => _editor.WriteFolderCover || _lookupFolderCover;

    /// <summary>The album in the editor, as it looks with the edits so far.</summary>
    public IReadOnlyList<Track> CurrentTracks => _album >= 0 ? _albums[_album].Current : [];

    public AlbumTagsPanel()
    {
        MaxHeight = 620; // the panel scrolls inside itself, so its dialog never needs to
        var grid = _grid = new Grid { ColumnSpacing = 24 };
        grid.SizeChanged += (_, _) => FitSoon();   // a taller album can push the panel past the dialog's bottom
        // ...and it shrinks to what fits in the dialog, so the bottom of the album list is never hidden.
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += XamlRoot_Changed;
            FitSoon();
        };
        Unloaded += (_, _) => { if (XamlRoot != null) XamlRoot.Changed -= XamlRoot_Changed; };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => FitSoon());
        RegisterPropertyChangedCallback(MaxHeightProperty, (_, _) => ApplyHeight());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _albumList.SelectionChanged += AlbumList_SelectionChanged;
        // The album list keeps its scroll position when it's rebuilt and when the dialog comes back from Look Up Online.
        _albumList.Loaded += (_, _) =>
        {
            HookAlbumScroller();
            RestoreAlbumScroll();
        };
        _albumList.Unloaded += (_, _) => _holdAlbumOffset = true;
        _albumList.KeyDown += (_, e) =>
        {
            if (Selectable && e.Key == Windows.System.VirtualKey.Delete && _album >= 0)
            {
                RemoveAlbum(_album);
                e.Handled = true;
            }
        };
        _albumList.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(_albumList);

        // Right side: the editor and the songs, scrolling by themselves. The album list on the left stays where it is
        // and scrolls on its own when there are many albums. It's as tall as the right side, up to the panel's height.
        var right = new Grid { RowSpacing = 16, Padding = new Thickness(0, 0, 16, 0) };
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _albumList.Height = 0;
        right.SizeChanged += (_, e) =>
        {
            _rightHeight = e.NewSize.Height;
            ApplyHeight();
        };
        var rightScroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(rightScroll, 1);
        grid.Children.Add(rightScroll);
        right.Children.Add(_editor);

        // The album's songs, one by one, under the album fields (only when there's more than one song).
        _editor.MoveFeaturedChanged += () => _songs.SetFeaturing(_editor.MoveFeatured);
        _songs.IncludedChanged += () =>
        {
            foreach (var r in _songs.Rows)
            {
                var key = PathUtil.Key(r.Track.Path);
                if (r.Included) _unticked.Remove(key);
                else _unticked.Add(key);
            }
            RefreshAlbumList();
            SelectionChanged?.Invoke();
        };
        Grid.SetRow(_songs, 1);
        right.Children.Add(_songs);

        var lookUp = new Button { Content = Labelled("", "Look Up Online…") };
        lookUp.Click += (_, _) =>
        {
            if (_album < 0 || !Validate()) return;
            Save();
            LookUpClicked?.Invoke();
        };
        lookUp.HorizontalAlignment = HorizontalAlignment.Stretch;
        _editor.AddUnderArt(lookUp);
        var footer = new Grid();
        footer.Children.Add(_note);
        Grid.SetRow(footer, 2);
        right.Children.Add(footer);
        Content = grid;
    }

    /// <summary>Shows these songs grouped by album, with no edits, starting with the first album.</summary>
    public void Load(IEnumerable<Track> tracks)
    {
        _albums = tracks.GroupBy(Grouping.AlbumKey)
            .OrderBy(g => g.First().GroupArtist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.First().Album, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new AlbumGroup(g.OrderBy(t => t.DiscNo).ThenBy(t => t.TrackNo).ToList())).ToList();
        _album = -1;
        _lookupFolderCover = false;
        _unticked.Clear();
        _albumOffset = 0; // new songs: start at the top
        _albumList.Visibility = _albums.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RefreshAlbumList();
        if (_albums.Count > 0) ShowAlbum(0);
    }

    public bool Validate() => _editor.Validate();

    /// <summary>Folds what's typed in the editor into the current album's edits (and shows the result).</summary>
    public void Save(bool reload = true)
    {
        if (_album < 0) return;
        var a = _albums[_album];
        var changes = _editor.GetChanges();
        var moveFeatured = _editor.MoveFeatured;
        var current = a.Current;
        for (int i = 0; i < a.Sources.Count; i++)
        {
            var c = changes.Clone();
            if (moveFeatured)
            {
                var artist = c.Artist ?? current[i].Artist;
                var title = c.Title ?? current[i].Title;
                var (newArtist, newTitle) = Featuring.MoveToTitle(artist, title);
                if (newArtist != artist) c.Artist = newArtist;
                if (newTitle != title) c.Title = newTitle;
            }
            if (i < _songs.Rows.Count) _songs.Rows[i].ApplyTo(c);
            if (!c.IsEmpty) a.Add(a.Sources[i], c);
        }
        RefreshAlbumList();
        if (reload) ShowAlbum(_album);
    }

    /// <summary>The edits Look Up Online collected for <see cref="CurrentTracks"/> (nothing has been written).</summary>
    public void UseLookup(IEnumerable<(Track Track, TagChanges Changes)> edits, bool folderCover)
    {
        var byKey = _albums.SelectMany(a => a.Sources.Select(t => (a, t))).ToDictionary(x => PathUtil.Key(x.t.Path));
        foreach (var (t, c) in edits)
            if (byKey.TryGetValue(PathUtil.Key(t.Path), out var x)) x.a.Add(x.t, c);
        _lookupFolderCover |= folderCover;
        RefreshAlbumList();
        if (_album >= 0) ShowAlbum(_album);
    }

    /// <summary>Every song's collected changes, by path key.</summary>
    public Dictionary<string, TagChanges> AllEdits() =>
        _albums.SelectMany(a => a.Edits).ToDictionary(kv => kv.Key, kv => kv.Value);

    /// <summary>Every changed song with its changes.</summary>
    public List<(Track Track, TagChanges Changes)> EditedTracks() =>
        _albums.SelectMany(a => a.Sources.Where(t => a.Edits.ContainsKey(PathUtil.Key(t.Path))).Select(t => (t, a.Edits[PathUtil.Key(t.Path)]))).ToList();

    /// <summary>
    /// Leaves an album out of the import (its songs and edits go with it). The last album can't be removed: Cancel
    /// does that. Nothing on disk changes; going back and choosing the sources again brings it back.
    /// </summary>
    private void RemoveAlbum(int index)
    {
        if (!Selectable || _albums.Count <= 1 || index < 0 || index >= _albums.Count) return;
        foreach (var t in _albums[index].Sources) _unticked.Remove(PathUtil.Key(t.Path));
        _albums.RemoveAt(index);
        if (index == _album)
        {
            // What was typed for it is dropped with it; show the album that took its place.
            _album = -1;
            RefreshAlbumList();
            ShowAlbum(Math.Min(index, _albums.Count - 1));
        }
        else
        {
            if (index < _album) _album--;
            RefreshAlbumList();
        }
        SelectionChanged?.Invoke();
    }

    // ---------------- height ----------------

    private readonly Grid _grid;
    private double _rightHeight;
    private double _fitHeight = double.PositiveInfinity;   // what fits in the dialog
    private double _fitShortfall;                          // how much the fit estimate turned out too tall
    private ScrollViewer? _dialogScroller;

    /// <summary>The panel's height limit: its MaxHeight, or less when the dialog has less room.</summary>
    private double HeightCap => Math.Min(MaxHeight, _fitHeight);

    private void ApplyHeight()
    {
        _grid.MaxHeight = HeightCap;
        _albumList.Height = Math.Min(_rightHeight, HeightCap);
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => FitSoon();

    private void FitSoon() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitToDialog);

    /// <summary>
    /// Works out how tall the panel can be without being cut off: the dialog's largest height (its limit, or the
    /// window if that's smaller), minus its title and buttons, minus whatever sits above the panel. This doesn't depend
    /// on how tall the panel is now, so the panel can still grow when an album has more songs.
    /// </summary>
    private void FitToDialog()
    {
        if (XamlRoot is null || Visibility != Visibility.Visible || !IsLoaded) return;
        double fit = double.PositiveInfinity;
        ScrollViewer? content = null;
        Border? dialog = null;
        var scrollers = new List<ScrollViewer>();
        for (var p = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(this); p != null; p = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(p))
        {
            if (p is ScrollViewer sv)
            {
                scrollers.Add(sv);
                if (sv.Name == "ContentScrollViewer") content = sv;      // the dialog's own scrolling area
                else if (!double.IsInfinity(sv.MaxHeight)) fit = Math.Min(fit, sv.MaxHeight - TopIn(sv));
            }
            else if (p is Border { Name: "BackgroundElement" } b) { dialog = b; break; }  // the dialog's box
        }
        if (content != null && dialog != null && content.ActualHeight > 0)
        {
            if (!ReferenceEquals(content, _dialogScroller))
            {
                _dialogScroller = content;
                content.SizeChanged += (_, _) => FitToDialog();
            }
            var chrome = dialog.ActualHeight - content.ActualHeight;   // title, buttons, padding
            var tallest = Math.Min(dialog.MaxHeight, XamlRoot.Size.Height);
            fit = Math.Min(fit, tallest - chrome - TopIn(content));
        }
        // Check the estimate against what's really on screen: if the panel's bottom sticks out of a scroll area that's
        // full, it's cut off by that much. Remember the shortfall (it's a fixed error in the estimate, so it stays),
        // which keeps the panel from growing back into the cut-off area.
        foreach (var sv in scrollers)
        {
            if (sv.ScrollableHeight < 0.5 || ActualHeight <= 0) continue;
            var bottom = TransformToVisual(sv).TransformPoint(new Windows.Foundation.Point(0, ActualHeight)).Y;
            var over = bottom - sv.ViewportHeight;
            if (over > 0.5) _fitShortfall += Math.Ceiling(over);
        }
        if (!double.IsInfinity(fit)) fit -= _fitShortfall;
        var next = double.IsInfinity(fit) ? fit : Math.Max(240, Math.Floor(fit) - 2);
        if (next == _fitHeight) return;
        _fitHeight = next;
        ApplyHeight();
    }

    /// <summary>How far down this panel starts inside the scroll area's content.</summary>
    private double TopIn(ScrollViewer sv) => TransformToVisual(sv).TransformPoint(default).Y + sv.VerticalOffset;

    // ---------------- album list scroll position ----------------

    private ScrollViewer? _albumScroller;
    private double _albumOffset;      // where the album list was scrolled to
    private bool _holdAlbumOffset;    // the list is being rebuilt or re-shown: don't take its scroll position as the new one

    private void HookAlbumScroller()
    {
        if (_albumScroller != null) return;
        _albumScroller = FindChild<ScrollViewer>(_albumList);
        if (_albumScroller != null)
            _albumScroller.ViewChanged += (_, _) => { if (!_holdAlbumOffset) _albumOffset = _albumScroller.VerticalOffset; };
    }

    /// <summary>Scrolls the album list back to where it was, once its items are laid out.</summary>
    private void RestoreAlbumScroll(int tries = 8)
    {
        _holdAlbumOffset = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_albumList.IsLoaded || _albumScroller is not { } sv) return; // tried again when it's shown
            // Right after a rebuild the list may not be tall enough yet to scroll that far: wait a moment.
            if (sv.ScrollableHeight + 1 < _albumOffset && tries > 0)
            {
                RestoreAlbumScroll(tries - 1);
                return;
            }
            sv.ChangeView(null, _albumOffset, null, disableAnimation: true);
            _holdAlbumOffset = false;
        });
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private void RefreshAlbumList()
    {
        _suppressAlbumChange = true;
        _holdAlbumOffset = true; // clearing the list scrolls it to the top
        _albumList.Items.Clear();
        for (int index = 0; index < _albums.Count; index++)
        {
            var a = _albums[index];
            var t = a.Current[0];
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var album = string.IsNullOrWhiteSpace(t.Album) ? "Unknown album" : t.Album;
            var artist = string.IsNullOrWhiteSpace(t.GroupArtist) ? "Unknown artist" : t.GroupArtist;
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = album, TextTrimming = TextTrimming.CharacterEllipsis });
            // "3 of 10" when some songs are unticked; dimmed when none are left.
            var chosen = a.Sources.Count(IsIncluded);
            var count = chosen == a.Sources.Count ? $"{a.Sources.Count}" : $"{chosen} of {a.Sources.Count}";
            text.Children.Add(new TextBlock { Text = $"{artist} · {count}", FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
            if (chosen == 0) text.Opacity = 0.45;
            row.Children.Add(text);
            var check = new FontIcon { Glyph = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Visibility = a.Edited ? Visibility.Visible : Visibility.Collapsed };
            Grid.SetColumn(check, 1);
            row.Children.Add(check);
            ToolTipService.SetToolTip(row, Selectable ? $"{album}\n{artist}\nRight-click to remove it from the import" : $"{album}\n{artist}");
            var item = new ListViewItem { Content = row };
            if (Selectable)
            {
                var i = index;
                item.ContextRequested += (_, e) =>
                {
                    var menu = new MenuFlyout();
                    var remove = TrackMenu.Item("Remove from import", "", () => RemoveAlbum(i));
                    remove.IsEnabled = _albums.Count > 1;
                    menu.Items.Add(remove);
                    if (e.TryGetPosition(item, out var at)) menu.ShowAt(item, at);
                    else menu.ShowAt(item);
                    e.Handled = true;
                };
            }
            _albumList.Items.Add(item);
        }
        _albumList.SelectedIndex = _album;
        _suppressAlbumChange = false;
        RestoreAlbumScroll();
    }

    private void ShowAlbum(int index)
    {
        _album = index;
        var a = _albums[index];
        var current = a.Current;
        _editor.Load(current, a.PendingCover);
        _songs.Load(current, _editor.MoveFeatured, Selectable ? IsIncluded : null);
        _songs.Visibility = current.Count > 1 || Selectable ? Visibility.Visible : Visibility.Collapsed;
        _suppressAlbumChange = true;
        _albumList.SelectedIndex = index;
        _suppressAlbumChange = false;
    }

    private void AlbumList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAlbumChange || _albumList.SelectedIndex < 0 || _albumList.SelectedIndex == _album) return;
        var next = _albumList.SelectedIndex;
        if (!_editor.Validate())
        {
            _suppressAlbumChange = true;
            _albumList.SelectedIndex = _album;
            _suppressAlbumChange = false;
            return;
        }
        Save(reload: false);
        ShowAlbum(next);
    }

    private static StackPanel Labelled(string glyph, string text)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        p.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        p.Children.Add(new TextBlock { Text = text });
        return p;
    }
}
