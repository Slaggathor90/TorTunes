using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Controls;

public sealed partial class AlbumTile : UserControl
{
    private Album? _album;
    private int _decodeSize;

    public AlbumTile()
    {
        InitializeComponent();
        ApplySize();
        // Drag the whole album onto a playlist in the sidebar.
        CanDrag = true;
        DragStarting += (_, e) => TrackDrag.Begin(e, _album);
        // A recycled tile may have been off screen while the size changed.
        Loaded += (_, _) => { if (Width != Size) ApplySize(); };
        DataContextChanged += (_, _) =>
        {
            if (Width != Size) ApplySize();
            Bind(DataContext as Album);
        };
    }

    public Album? Album => _album;

    /// <summary>Cover width for every tile (the Albums page size slider).</summary>
    public static double Size { get; set; } = AppSettings.DefaultTileSize;

    /// <summary>Pixels to decode covers at for a tile size: two steps, so resizing rarely reloads pictures.</summary>
    private static int DecodeSizeFor(double size) => size <= 200 ? 360 : 640;

    /// <summary>Resizes the tile to <see cref="Size"/>, reloading the cover if it now needs a sharper picture.</summary>
    public void ApplySize()
    {
        Width = Size;
        CoverBorder.Width = CoverBorder.Height = Size;
        var decode = DecodeSizeFor(Size);
        if (decode != _decodeSize && _decodeSize != 0 && _album != null) _ = LoadCover(_album, decode);
        _decodeSize = decode;
    }

    /// <summary>Key of the album currently expanded on the Albums page; its tile gets an accent outline.</summary>
    public static string? HighlightKey { get; set; }

    public bool IsSelected
    {
        set => SelectedOverlay.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Bind(Album? album)
    {
        IsSelected = album != null && album.Key == HighlightKey;
        if (ReferenceEquals(album, _album)) return;
        var sameCover = SameCover(_album, album);
        _album = album;
        TitleText.Text = album?.Title ?? "";
        ArtistText.Text = album?.Artist ?? "";
        if (sameCover) return; // only the text changed: keep the picture on screen instead of flashing it
        CoverImage.Source = null;
        if (album == null) return;
        await LoadCover(album, DecodeSizeFor(Size));
    }

    private async Task LoadCover(Album album, int decode)
    {
        var src = await CoverLoader.LoadAsync(album.CoverTrack, decode);
        if (ReferenceEquals(_album, album)) CoverImage.Source = src; // the tile may have been recycled meanwhile
    }

    /// <summary>Both albums show the same artwork (e.g. the same album after a tag edit).</summary>
    internal static bool SameCover(Album? a, Album? b) =>
        a != null && b != null && a.Tracks.Count > 0 && b.Tracks.Count > 0 &&
        a.CoverTrack.HasCover && b.CoverTrack.HasCover && a.CoverTrack.CoverHash == b.CoverTrack.CoverHash;

    // ---------- drop an image to set the album's cover (SPEC §6) ----------

    private void Cover_DragOver(object sender, DragEventArgs e)
    {
        if (_album != null && CoverDrop.CanAccept(e.DataView))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Set as album cover";
            CoverBorder.BorderThickness = new Thickness(3);
        }
    }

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
