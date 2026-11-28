using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>Loads album art for display, using the thumbnail cache.</summary>
public static class CoverLoader
{
    public static async Task<ImageSource?> LoadAsync(Track t, int size)
    {
        if (!t.HasCover) return null;
        var path = await Task.Run(() => App.Covers.GetThumbnailPath(t, size));
        if (path == null) return null;
        return new BitmapImage(new Uri(path)) { DecodePixelWidth = size, DecodePixelType = DecodePixelType.Logical };
    }
}
