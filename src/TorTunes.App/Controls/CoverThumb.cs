using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core.Library;

namespace TorTunes.App.Controls;

/// <summary>A small album cover for the gallery's strip (the album's DataContext). The album name is the tooltip.</summary>
public sealed partial class CoverThumb : UserControl
{
    public const double Size = 104;
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private Album? _album;

    public CoverThumb()
    {
        var placeholder = new FontIcon { Glyph = "", FontSize = 28, Opacity = 0.4 };
        var grid = new Grid();
        grid.Children.Add(placeholder);
        grid.Children.Add(_image);
        Content = new Border
        {
            Width = Size,
            Height = Size,
            CornerRadius = new CornerRadius(4),
            Background = ThemeBrushes.Get("ControlFillColorSecondaryBrush", Windows.UI.Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            Child = grid,
        };
        DataContextChanged += (_, _) => Bind(DataContext as Album);
    }

    public Album? Album => _album;

    private async void Bind(Album? album)
    {
        if (ReferenceEquals(album, _album)) return;
        var sameCover = AlbumTile.SameCover(_album, album);
        _album = album;
        ToolTipService.SetToolTip(this, album == null ? null : $"{album.Title}\n{album.Artist}");
        if (sameCover) return;
        _image.Source = null;
        if (album == null) return;
        var src = await CoverLoader.LoadAsync(album.CoverTrack, 208);
        if (ReferenceEquals(_album, album)) _image.Source = src;
    }
}
