using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>
/// The tag editor's fields and art well, for one or many tracks. Fields whose values differ across the tracks show
/// "Multiple values" and are only written if the user types into them (SPEC §6). Used by the tag editor dialog and by
/// the Tags step of Import, which loads one album after another into the same panel.
/// </summary>
public sealed partial class TagEditorPanel : UserControl
{
    private const string Multiple = "Multiple values";

    private sealed class Field(string? original, bool isNumber)
    {
        public string? Original { get; } = original; // null = differs across the tracks
        public string LoadedText => Original ?? "";
        public bool IsNumber { get; } = isNumber;
        public bool Touched { get; set; }
    }

    /// <summary>One editable field: a TextBox, or an AutoSuggestBox that offers values from the library.</summary>
    private sealed record FieldDef(Control Box, Func<string> GetText, Action<string> SetText, Action<string> SetPlaceholder, Func<Track, string> Get, bool Number);

    private readonly FieldDef[] _defs;
    private readonly Dictionary<Control, Field> _fields = [];
    private IReadOnlyList<Track> _tracks = [];
    private readonly AutoSuggestBox[] _suggestBoxes;
    private List<Track>? _pool;
    private readonly Dictionary<AutoSuggestBox, List<string>> _names = [];
    private byte[]? _newCover;
    private bool _removeCover;
    private int _loadVersion;

    public bool WriteFolderCover => FolderCoverCheck.IsChecked == true;

    /// <summary>Also move "feat." credits from each song's artist into its title.</summary>
    public bool MoveFeatured => FeatCheck.Visibility == Visibility.Visible && FeatCheck.IsChecked == true;

    /// <summary>Puts a control under the art well and its checkbox.</summary>
    public void AddUnderArt(UIElement element) => ArtExtras.Children.Add(element);

    /// <summary>The "feat." checkbox was ticked or unticked.</summary>
    public event Action? MoveFeaturedChanged;

    public TagEditorPanel()
    {
        InitializeComponent();
        FeatCheck.Checked += (_, _) => MoveFeaturedChanged?.Invoke();
        FeatCheck.Unchecked += (_, _) => MoveFeaturedChanged?.Invoke();
        FolderCoverCheck.IsChecked = App.Settings.WriteFolderCover;
        FieldDef Text(TextBox b, Func<Track, string> get, bool number = false) =>
            new(b, () => b.Text, s => b.Text = s, s => b.PlaceholderText = s, get, number);
        FieldDef Suggest(AutoSuggestBox b, Func<Track, string> get, bool number = false) =>
            new(b, () => b.Text, s => b.Text = s, s => b.PlaceholderText = s, get, number);
        _defs =
        [
            Text(TitleBox, t => t.Title),
            Suggest(ArtistBox, t => t.Artist),
            Suggest(AlbumArtistBox, t => t.AlbumArtist),
            Suggest(AlbumBox, t => t.Album),
            Suggest(GenreBox, t => t.Genre),
            Text(YearBox, t => Num(t.Year), true),
            Text(TrackBox, t => Num(t.TrackNo), true),
            Suggest(TrackTotalBox, t => Num(t.TrackTotal), true),
            Suggest(DiscBox, t => Num(t.DiscNo), true),
            Suggest(DiscTotalBox, t => Num(t.DiscTotal), true),
            Suggest(ComposerBox, t => t.Composer),
            Text(CommentBox, t => t.Comment),
        ];
        _suggestBoxes = [ArtistBox, AlbumArtistBox, AlbumBox, GenreBox, ComposerBox, TrackTotalBox, DiscBox, DiscTotalBox];
        // TextChanged also fires (later) for text set by Load, so only text that differs from what was loaded counts.
        foreach (var d in _defs)
        {
            void Check()
            {
                if (_fields.TryGetValue(d.Box, out var f) && d.GetText() != f.LoadedText) f.Touched = true;
            }
            if (d.Box is TextBox tb) tb.TextChanged += (_, _) => Check();
            else if (d.Box is AutoSuggestBox sb) sb.TextChanged += (_, _) => Check();
        }

        // Artist, album artist, album, composer: the names already in the library, filtered as you type, so the same
        // name is always spelled the same way. Typing is never limited to the list: a new name is fine.
        foreach (var box in new[] { ArtistBox, AlbumArtistBox, AlbumBox, ComposerBox })
            box.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                if (box.Text.Trim().Length == 0) box.IsSuggestionListOpen = false;
                else ShowList(box, TagSuggestions.Filter(LibraryNames(box), box.Text), box.Text);
            };

        // Genre: the same, plus the chevron that lists every genre.
        GenreBox.TextChanged += (_, e) =>
        {
            if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                ShowList(GenreBox, TagSuggestions.Filter(LibraryNames(GenreBox), GenreBox.Text), GenreBox.Text);
        };
        GenreBox.QuerySubmitted += (_, e) =>
        {
            // The chevron (or Enter without a pick): toggle the full list.
            if (e.ChosenSuggestion != null) return;
            if (GenreBox.IsSuggestionListOpen) { GenreBox.IsSuggestionListOpen = false; return; }
            // The list only opens while the box has focus, and the arrow doesn't give it focus by itself.
            GenreBox.Focus(FocusState.Programmatic);
            // Songs with different genres: the arrow lists those genres. Otherwise: every genre in the library.
            if (_fields.TryGetValue(GenreBox, out var f) && f.Original == null) ShowList(GenreBox, FileGenres(), null);
            else ShowList(GenreBox, LibraryNames(GenreBox), GenreBox.Text);
        };

        // Track and disc counts and the disc number: the numbers the rest of the album uses, shown when the box is
        // clicked or tabbed into, and narrowed down as you type.
        foreach (var box in new[] { TrackTotalBox, DiscBox, DiscTotalBox })
        {
            void ShowNumbers()
            {
                var typed = box.Text.Trim();
                ShowList(box, AlbumNumbers(box).Where(n => n.StartsWith(typed, StringComparison.Ordinal)).ToList(), typed);
            }
            box.GotFocus += (_, _) => { if (!box.IsSuggestionListOpen) ShowNumbers(); };
            box.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowNumbers(); };
        }

        // A click anywhere outside a suggestion box and its list closes the list. Empty parts of the dialog can't take
        // focus, so the list wouldn't close by itself: listen at the top of the dialog, even for handled clicks.
        Microsoft.UI.Xaml.Input.PointerEventHandler outsideClick = (_, e) => CloseListsIfOutside(e.GetCurrentPoint(null).Position);
        UIElement? clickRoot = null;
        Loaded += (_, _) =>
        {
            DependencyObject top = this;
            while (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(top) is { } parent) top = parent;
            if (top is UIElement root && !ReferenceEquals(root, clickRoot))
            {
                clickRoot?.RemoveHandler(PointerPressedEvent, outsideClick);
                clickRoot = root;
                root.AddHandler(PointerPressedEvent, outsideClick, handledEventsToo: true);
            }
        };
        Unloaded += (_, _) =>
        {
            clickRoot?.RemoveHandler(PointerPressedEvent, outsideClick);
            clickRoot = null;
        };
    }

    private void CloseListsIfOutside(Windows.Foundation.Point p)
    {
        foreach (var box in _suggestBoxes)
        {
            if (!box.IsSuggestionListOpen || Contains(box, p)) continue;
            // The suggestion list lives in a popup outside the box. (The dialog is an open popup too: skip the one we're in.)
            var inList = false;
            foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
                if (popup.Child is FrameworkElement child && !IsAncestorOf(child, this) && Contains(child, p)) inList = true;
            if (!inList) box.IsSuggestionListOpen = false;
        }
    }

    private static bool IsAncestorOf(DependencyObject ancestor, DependencyObject e)
    {
        for (var d = e; d != null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, ancestor)) return true;
        return false;
    }

    private static bool Contains(FrameworkElement e, Windows.Foundation.Point p)
    {
        try
        {
            var bounds = e.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));
            return bounds.Contains(p);
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Only the tags that aren't about one album or song: artist, album artist, genre, composer and comment. Title,
    /// album, year, numbers and art are hidden (and so never changed).
    /// </summary>
    public void UseArtistFields()
    {
        foreach (var e in new FrameworkElement[] { ArtPanel, TitleBox, AlbumBox, YearBox, NumbersRow })
            e.Visibility = Visibility.Collapsed;
        ArtColumn.Width = new GridLength(0);
        YearColumn.Width = new GridLength(0);
        Root.ColumnSpacing = 0;
    }

    /// <summary>
    /// Opens the box's list with these items; closed if there are none, or if the only one is what's typed already.
    /// <paramref name="typed"/> null: always open when there are items.
    /// </summary>
    private static void ShowList(AutoSuggestBox box, List<string> items, string? typed)
    {
        box.ItemsSource = items;
        box.IsSuggestionListOpen = items.Count > 0 && !(typed != null && items.Count == 1 && items[0] == typed.Trim());
    }

    /// <summary>The library's songs plus the ones being edited (which may not be in the library yet, during Import).</summary>
    private List<Track> Pool => _pool ??=
        _tracks.Concat(App.Library.AllTracks).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The names in the library for this box, built the first time they're needed.</summary>
    private List<string> LibraryNames(AutoSuggestBox box)
    {
        if (_names.TryGetValue(box, out var list)) return list;
        // An artist's name might be in either field, so both artist boxes offer both.
        list = box == ArtistBox || box == AlbumArtistBox ? TagSuggestions.Names(Pool, t => t.Artist, t => t.AlbumArtist)
            : box == AlbumBox ? TagSuggestions.Names(Pool, t => t.Album)
            : box == ComposerBox ? TagSuggestions.Names(Pool, t => t.Composer)
            : TagSuggestions.Names(Pool, t => t.Genre);
        _names[box] = list;
        return list;
    }

    /// <summary>What this box will hold for this song after saving: what's typed, or (a "Multiple values" box left alone) its own value.</summary>
    private string ValueAfterSave(Control box, string current)
    {
        var f = _fields[box];
        return f.Original != null || f.Touched ? TextOf(box).Trim() : current;
    }

    /// <summary>
    /// Disc number, disc count or track count suggestions, from the album the songs will be on (as the Album, Album
    /// Artist and Artist boxes say now). Track counts are for the disc being edited, if there's one.
    /// </summary>
    private List<string> AlbumNumbers(AutoSuggestBox box)
    {
        if (_tracks.Count == 0) return [];
        var songs = _tracks.Select(t => new Track
        {
            Album = ValueAfterSave(AlbumBox, t.Album),
            AlbumArtist = ValueAfterSave(AlbumArtistBox, t.AlbumArtist),
            Artist = ValueAfterSave(ArtistBox, t.Artist),
        }).ToList();
        var album = TagSuggestions.AlbumTracks(Pool, songs).ToList();
        if (box == DiscBox) return TagSuggestions.DiscNumbers(album);
        if (box == DiscTotalBox) return TagSuggestions.DiscTotals(album);
        var discs = _tracks.Select(t => ValueAfterSave(DiscBox, Num(t.DiscNo))).Distinct().ToList();
        var disc = discs.Count == 1 && int.TryParse(discs[0], out var d) ? d : 0;
        return TagSuggestions.TrackTotals(album, disc);
    }

    /// <summary>The genres the songs being edited have now, most common first.</summary>
    private List<string> FileGenres() =>
        _tracks.Select(t => t.Genre?.Trim() ?? "").Where(g => g.Length > 0)
            .GroupBy(g => g, StringComparer.CurrentCultureIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.Key).ToList();

    /// <summary>
    /// Shows these tracks, discarding anything typed so far. <paramref name="pendingCover"/> is art that will be written
    /// but isn't in the files yet (shown as the current art).
    /// </summary>
    public void Load(IReadOnlyList<Track> tracks, byte[]? pendingCover = null)
    {
        _tracks = tracks;
        _pool = null;
        _names.Clear();
        foreach (var box in _suggestBoxes) box.IsSuggestionListOpen = false;
        _fields.Clear();
        foreach (var d in _defs)
        {
            var values = tracks.Select(t => d.Get(t) ?? "").Distinct().ToList();
            var f = new Field(values.Count == 1 ? values[0] : null, d.Number);
            _fields[d.Box] = f;
            d.SetText(f.LoadedText);
            d.SetPlaceholder(f.Original == null ? Multiple : "");
        }

        // Only offered when some of these songs credit a featured artist in the Artist tag.
        var featured = tracks.Count(t => Featuring.HasFeatured(t.Artist));
        FeatCheck.Visibility = featured > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (featured > 0)
        {
            FeatCheck.Content = tracks.Count == 1
                ? "Move the \"feat.\" artist to the title"
                : $"Move \"feat.\" artists to the title ({featured} of {tracks.Count} songs)";
            FeatCheck.IsChecked = App.Settings.FeaturedInTitle;
        }

        _newCover = null;
        _removeCover = false;
        ArtImage.Source = null;
        ArtPlaceholder.Visibility = Visibility.Visible;
        ArtPlaceholderText.Text = "Drop an image here";
        ArtInfo.Text = "";
        _ = LoadArtAsync(++_loadVersion, pendingCover);
    }

    /// <summary>False (and the bad field focused) if a number field holds something that isn't a number.</summary>
    public bool Validate()
    {
        foreach (var d in _defs)
        {
            var text = d.GetText().Trim();
            if (d.Number && Changed(d.Box) && text.Length > 0 && !int.TryParse(text, out _))
            {
                d.Box.Focus(FocusState.Programmatic);
                (d.Box as TextBox)?.SelectAll();
                return false;
            }
        }
        return true;
    }

    private string TextOf(Control box) => box switch
    {
        TextBox t => t.Text,
        AutoSuggestBox s => s.Text,
        _ => "",
    };

    private bool Changed(Control box)
    {
        var f = _fields[box];
        return f.Original == null ? f.Touched : TextOf(box).Trim() != f.Original;
    }

    public TagChanges GetChanges()
    {
        string? S(Control b) => Changed(b) ? TextOf(b).Trim() : null;
        int? N(Control b) => Changed(b) ? (int.TryParse(TextOf(b).Trim(), out var v) ? v : 0) : null;
        return new TagChanges
        {
            Title = S(TitleBox), Artist = S(ArtistBox), AlbumArtist = S(AlbumArtistBox), Album = S(AlbumBox), Genre = S(GenreBox),
            Year = N(YearBox), TrackNo = N(TrackBox), TrackTotal = N(TrackTotalBox), DiscNo = N(DiscBox), DiscTotal = N(DiscTotalBox),
            Composer = S(ComposerBox), Comment = S(CommentBox),
            Cover = _newCover,
            RemoveCover = _removeCover && _newCover == null,
        };
    }

    private static string Num(int n) => n > 0 ? n.ToString() : "";

    // ---------- art well ----------

    private async Task LoadArtAsync(int version, byte[]? pendingCover)
    {
        if (pendingCover != null)
        {
            await ShowImage(pendingCover);
            if (version != _loadVersion) return;
            var (pw, ph) = ImageTools.Size(pendingCover);
            ArtInfo.Text = $"{pw} × {ph} · {Format.Bytes(pendingCover.Length)}";
            RemoveArtButton.IsEnabled = true;
            return;
        }
        var hashes = _tracks.Select(t => t.HasCover ? t.CoverHash : "").Distinct().ToList();
        if (hashes.Count > 1)
        {
            ArtPlaceholderText.Text = "Multiple images.\nDrop an image to use one for all.";
            RemoveArtButton.IsEnabled = true;
            return;
        }
        if (_tracks.Count == 0 || !_tracks[0].HasCover)
        {
            RemoveArtButton.IsEnabled = false;
            return;
        }
        var t0 = _tracks[0];
        RemoveArtButton.IsEnabled = true;
        var image = await CoverLoader.LoadAsync(t0, 400);
        if (version != _loadVersion || _newCover != null || _removeCover) return;
        ArtImage.Source = image;
        if (image != null) ArtPlaceholder.Visibility = Visibility.Collapsed;
        var full = await Task.Run(() => TagReader.ReadCover(t0.Path));
        if (version != _loadVersion || _newCover != null || _removeCover) return;
        if (full != null)
        {
            var (w, h) = ImageTools.Size(full);
            ArtInfo.Text = $"{w} × {h} · {Format.Bytes(full.Length)}";
        }
    }

    private async Task ShowImage(byte[] bytes)
    {
        var bmp = new BitmapImage { DecodePixelWidth = 400 };
        using var ms = new MemoryStream(bytes);
        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        ArtImage.Source = bmp;
        ArtPlaceholder.Visibility = Visibility.Collapsed;
    }

    private async Task SetNewCover(byte[] bytes)
    {
        var (w, h) = ImageTools.Size(bytes);
        if (w == 0)
        {
            ArtInfo.Text = "That file isn't a readable image.";
            return;
        }
        Core.Breadcrumbs.Note($"cover: new image {w}x{h}, {bytes.Length} bytes");
        try { await ShowImage(bytes); }
        catch (Exception ex)
        {
            App.LogError(ex);
            ArtInfo.Text = "TorTunes can't show that image, so it wasn't used.";
            return;
        }
        _newCover = bytes;
        _removeCover = false;
        RemoveArtButton.IsEnabled = true;
        var resize = App.Settings.ResizeCoverOnEmbed && Math.Max(w, h) > App.Settings.CoverMaxPx;
        ArtInfo.Text = $"{w} × {h} · {Format.Bytes(bytes.Length)}" + (resize ? $"\nWill be resized to {App.Settings.CoverMaxPx} px" : "");
    }

    private void Art_DragOver(object sender, DragEventArgs e)
    {
        if (!CoverDrop.CanAccept(e.DataView)) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Use as cover";
        ArtWell.BorderThickness = new Thickness(3);
    }

    private void Art_DragLeave(object sender, DragEventArgs e) => ArtWell.BorderThickness = new Thickness(0);

    private async void Art_Drop(object sender, DragEventArgs e)
    {
        ArtWell.BorderThickness = new Thickness(0);
        var def = e.GetDeferral();
        try
        {
            Core.Breadcrumbs.Note("cover: image dropped on the tag editor");
            var bytes = await CoverDrop.ReadImageAsync(e.DataView);
            if (bytes != null) await SetNewCover(bytes);
        }
        catch (Exception ex) { App.LogError(ex); ArtInfo.Text = "That image couldn't be used."; }
        finally { def.Complete(); }
    }

    private async void ChooseArt_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        try
        {
            Core.Breadcrumbs.Note("cover: choosing an image file");
            var file = await picker.PickSingleFileAsync();
            if (file != null) { Core.Breadcrumbs.Note($"cover: chose {file.Path}"); await SetNewCover(await File.ReadAllBytesAsync(file.Path)); }
        }
        catch (Exception ex) { App.LogError(ex); ArtInfo.Text = "That image couldn't be used."; }
    }

    private void RemoveArt_Click(object sender, RoutedEventArgs e)
    {
        _newCover = null;
        _removeCover = true;
        ArtImage.Source = null;
        ArtPlaceholder.Visibility = Visibility.Visible;
        ArtPlaceholderText.Text = "Art will be removed";
        ArtInfo.Text = "";
        RemoveArtButton.IsEnabled = false;
    }
}
