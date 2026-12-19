using Microsoft.UI.Xaml;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TorTunes.App.Services;

/// <summary>Drag-and-drop of an image onto an album or track selection to set embedded cover art (SPEC §6).</summary>
public static class CoverDrop
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif" };

    public static bool CanAccept(DataPackageView v) =>
        v.Contains(StandardDataFormats.StorageItems) || v.Contains(StandardDataFormats.Bitmap);

    public static async Task<byte[]?> ReadImageAsync(DataPackageView v)
    {
        try
        {
            if (v.Contains(StandardDataFormats.StorageItems))
            {
                var items = await v.GetStorageItemsAsync();
                var file = items.OfType<StorageFile>().FirstOrDefault(f => ImageExtensions.Contains(Path.GetExtension(f.Name)));
                if (file != null) return await File.ReadAllBytesAsync(file.Path);
            }
            if (v.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await v.GetBitmapAsync();
                using IRandomAccessStreamWithContentType stream = await reference.OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(ms);
                return ms.ToArray();
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex);
        }
        App.MainWindow.ShowError("That isn't an image TorTunes can use. Drop a JPEG, PNG, WebP, BMP or GIF file.");
        return null;
    }

    public static async Task ApplyAsync(XamlRoot root, IReadOnlyList<Track> tracks, byte[] image)
    {
        try
        {
            _ = Core.Audio.ImageTools.Size(image) is (0, 0) ? throw new InvalidDataException() : 0;
        }
        catch
        {
            App.MainWindow.ShowError("That file isn't a readable image.");
            return;
        }
        Core.Breadcrumbs.Note($"cover: applying to {tracks.Count} songs");
        await TagActions.ApplyAsync(tracks, new TagChanges { Cover = image });
    }
}
