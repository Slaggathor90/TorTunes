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

    /// <summary>One editable field: a TextBox, or the genre AutoSuggestBox.</summary>
    private sealed record FieldDef(Control Box, Func<string> GetText, Action<string> SetText, Action<string> SetPlaceholder, Func<Track, string> Get, bool Number);

    private readonly FieldDef[] _defs;
    private readonly Dictionary<Control, Field> _fields = [];
    private IReadOnlyList<Track> _tracks = [];
    private List<string>? _genres;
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
        _defs =
        [
            Text(TitleBox, t => t.Title),
            Text(ArtistBox, t => t.Artist),
            Text(AlbumArtistBox, t => t.AlbumArtist),
            Text(AlbumBox, t => t.Album),
            new(GenreBox, () => GenreBox.Text, s => GenreBox.Text = s, s => GenreBox.PlaceholderText = s, t => t.Genre, false),
            Text(YearBox, t => Num(t.Year), true),
            Text(TrackBox, t => Num(t.TrackNo), true),
            Text(TrackTotalBox, t => Num(t.TrackTotal), true),
            Text(DiscBox, t => Num(t.DiscNo), true),
            Text(DiscTotalBox, t => Num(t.DiscTotal), true),
            Text(ComposerBox, t => t.Composer),
            Text(CommentBox, t => t.Comment),
        ];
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

        // Genre: the genres already in the library, filtered as you type, so the same genre is always spelled the same way.
        GenreBox.TextChanged += (_, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowGenres(GenreBox.Text); };
        GenreBox.QuerySubmitted += (_, e) =>
        {
            // The chevron (or Enter without a pick): toggle the full list.
            if (e.ChosenSuggestion != null) return;
            if (GenreBox.IsSuggestionListOpen) { GenreBox.IsSuggestionListOpen = false; return; }
            // The list only opens while the box has focus, and the arrow doesn't give it focus by itself.
            GenreBox.Focus(FocusState.Programmatic);
            // Songs with different genres: the arrow lists those genres. Otherwise: every genre in the library.
            if (_fields.TryGetValue(GenreBox, out var f) && f.Original == null) ShowList(FileGenres());
            else ShowGenres("");
        };

        // A click anywhere outside the genre box and its list closes the list. Empty parts of the dialog can't take
        // focus, so the list wouldn't close by itself: listen at the top of the dialog, even for handled clicks.
        Microsoft.UI.Xaml.Input.PointerEventHandler outsideClick = (_, e) => CloseGenresIfOutside(e.GetCurrentPoint(null).Position);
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

    private void CloseGenresIfOutside(Windows.Foundation.Point p)
    {
        if (!GenreBox.IsSuggestionListOpen) return;
        if (Contains(GenreBox, p)) return;
        // The suggestion list lives in a popup outside the box. (The dialog is an open popup too: skip the one we're in.)
        foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
            if (popup.Child is FrameworkElement child && !IsAncestorOf(child, this) && Contains(child, p)) return;
        GenreBox.IsSuggestionListOpen = false;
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

    private void ShowGenres(string filter)
    {
        _genres ??= Grouping.GenreNames(App.Library.AllTracks.Concat(_tracks));
        var f = filter.Trim();
        var matches = f.Length == 0 ? _genres : _genres.Where(g => g.Contains(f, StringComparison.CurrentCultureIgnoreCase)).ToList();
        GenreBox.ItemsSource = matches;
        GenreBox.IsSuggestionListOpen = matches.Count > 0 && !(matches.Count == 1 && matches[0] == f);
    }

    private void ShowList(List<string> items)
    {
        GenreBox.ItemsSource = items;
        GenreBox.IsSuggestionListOpen = items.Count > 0;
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
        _genres = null;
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
        _newCover = bytes;
        _removeCover = false;
        await ShowImage(bytes);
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
            var bytes = await CoverDrop.ReadImageAsync(e.DataView);
            if (bytes != null) await SetNewCover(bytes);
        }
        finally { def.Complete(); }
    }

    private async void ChooseArt_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file != null) await SetNewCover(await File.ReadAllBytesAsync(file.Path));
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
