using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Controls;

public sealed partial class AlbumTile : UserControl
{
    private Album? _album;

    public AlbumTile()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as Album);
    }

    public Album? Album => _album;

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
        var src = await CoverLoader.LoadAsync(album.CoverTrack, 360);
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
