using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using TorTunes.App.Services;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;

namespace TorTunes.App.Views;

/// <summary>
/// Edit one or many tracks. Fields whose values differ across the selection show "Multiple values"
/// and are only written if the user types into them (SPEC §6).
/// </summary>
public sealed partial class TagEditorDialog : ContentDialog
{
    private const string Multiple = "Multiple values";

    private sealed class Field(TextBox box, string? original, bool isNumber)
    {
        public TextBox Box { get; } = box;
        public string? Original { get; } = original; // null = differs across the selection
        public bool IsNumber { get; } = isNumber;
        public bool Touched { get; set; }
        public bool Changed => Original == null ? Touched : Box.Text.Trim() != Original;
    }

    private readonly IReadOnlyList<Track> _tracks;
    private readonly Dictionary<string, Field> _fields = [];
    private byte[]? _newCover;
    private bool _removeCover;

    public bool WriteFolderCover => FolderCoverCheck.IsChecked == true;

    /// <summary>Also move "feat." credits from each song's artist into its title when saving.</summary>
    public bool MoveFeatured => FeatCheck.Visibility == Visibility.Visible && FeatCheck.IsChecked == true;

    public TagEditorDialog(IReadOnlyList<Track> tracks)
    {
        InitializeComponent();
        _tracks = tracks;
        Title = tracks.Count == 1 ? tracks[0].DisplayTitle : $"{tracks.Count} songs";
        FolderCoverCheck.IsChecked = App.Settings.WriteFolderCover;

        Add("Title", TitleBox, t => t.Title);
        Add("Artist", ArtistBox, t => t.Artist);
        Add("AlbumArtist", AlbumArtistBox, t => t.AlbumArtist);
        Add("Album", AlbumBox, t => t.Album);
        Add("Genre", GenreBox, t => t.Genre);
        Add("Year", YearBox, t => Num(t.Year), number: true);
        Add("Track", TrackBox, t => Num(t.TrackNo), number: true);
        Add("TrackTotal", TrackTotalBox, t => Num(t.TrackTotal), number: true);
        Add("Disc", DiscBox, t => Num(t.DiscNo), number: true);
        Add("DiscTotal", DiscTotalBox, t => Num(t.DiscTotal), number: true);
        Add("Composer", ComposerBox, t => t.Composer);
        Add("Comment", CommentBox, t => t.Comment);

        // Only offered when some of these songs credit a featured artist in the Artist tag.
        var featured = tracks.Count(t => Featuring.HasFeatured(t.Artist));
        if (featured > 0)
        {
            FeatCheck.Content = tracks.Count == 1
                ? "Move the \"feat.\" artist to the title"
                : $"Move \"feat.\" artists to the title ({featured} of {tracks.Count} songs)";
            FeatCheck.IsChecked = App.Settings.FeaturedInTitle;
            FeatCheck.Visibility = Visibility.Visible;
        }

        PrimaryButtonClick += (dialog, args) =>
        {
            var bad = _fields.Values.FirstOrDefault(f => f.IsNumber && f.Changed && f.Box.Text.Trim().Length > 0 && !int.TryParse(f.Box.Text.Trim(), out _));
            if (bad != null)
            {
                args.Cancel = true;
                bad.Box.Focus(FocusState.Programmatic);
                bad.Box.SelectAll();
            }
        };
        Loaded += async (_, _) => await LoadArtAsync();
    }

    private static string Num(int n) => n > 0 ? n.ToString() : "";

    private void Add(string name, TextBox box, Func<Track, string> get, bool number = false)
    {
        var values = _tracks.Select(t => get(t) ?? "").Distinct().ToList();
        var original = values.Count == 1 ? values[0] : null;
        var f = new Field(box, original, number);
        if (original != null) box.Text = original;
        else box.PlaceholderText = Multiple;
        box.TextChanged += (_, _) => f.Touched = true;
        _fields[name] = f;
    }

    private async Task LoadArtAsync()
    {
        var hashes = _tracks.Select(t => t.HasCover ? t.CoverHash : "").Distinct().ToList();
        if (hashes.Count > 1)
        {
            ArtPlaceholderText.Text = "Multiple images.\nDrop an image to use one for all.";
            RemoveArtButton.IsEnabled = true;
            return;
        }
        var t0 = _tracks[0];
        if (!t0.HasCover)
        {
            RemoveArtButton.IsEnabled = false;
            return;
        }
        ArtImage.Source = await CoverLoader.LoadAsync(t0, 400);
        var full = await Task.Run(() => TagReader.ReadCover(t0.Path));
        if (full != null)
        {
            var (w, h) = ImageTools.Size(full);
            ArtInfo.Text = $"{w} × {h} · {Format.Bytes(full.Length)}";
        }
    }

    public TagChanges GetChanges()
    {
        string? S(string k) => _fields[k].Changed ? _fields[k].Box.Text.Trim() : null;
        int? N(string k) => _fields[k].Changed ? (int.TryParse(_fields[k].Box.Text.Trim(), out var v) ? v : 0) : null;
        return new TagChanges
        {
            Title = S("Title"), Artist = S("Artist"), AlbumArtist = S("AlbumArtist"), Album = S("Album"), Genre = S("Genre"),
            Year = N("Year"), TrackNo = N("Track"), TrackTotal = N("TrackTotal"), DiscNo = N("Disc"), DiscTotal = N("DiscTotal"),
            Composer = S("Composer"), Comment = S("Comment"),
            Cover = _newCover,
            RemoveCover = _removeCover && _newCover == null,
        };
    }

    // ---------- art well ----------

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
        var bmp = new BitmapImage { DecodePixelWidth = 400 };
        using var ms = new MemoryStream(bytes);
        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        ArtImage.Source = bmp;
        ArtPlaceholder.Visibility = Visibility.Collapsed;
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
