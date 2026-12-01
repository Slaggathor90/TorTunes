using SkiaSharp;

namespace TorTunes.Core.Audio;

public static class ImageTools
{
    /// <summary>(width, height) of an encoded image, or (0,0) if it can't be read.</summary>
    public static (int Width, int Height) Size(byte[] data)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        return codec == null ? (0, 0) : (codec.Info.Width, codec.Info.Height);
    }

    /// <summary>
    /// Scales the image so its longest side is at most <paramref name="maxPx"/> and encodes it as JPEG.
    /// Images already small enough are returned unchanged when they are JPEG, or re-encoded otherwise.
    /// </summary>
    public static byte[] FitJpeg(byte[] data, int maxPx, int quality = 90, bool keepSmallOriginal = true)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data)) ?? throw new InvalidDataException("Not a supported image.");
        int w = codec.Info.Width, h = codec.Info.Height;
        bool isJpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        if (keepSmallOriginal && isJpeg && Math.Max(w, h) <= maxPx) return data;

        using var src = SKBitmap.Decode(data) ?? throw new InvalidDataException("Could not decode image.");
        double scale = Math.Min(1.0, maxPx / (double)Math.Max(w, h));
        int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));

        using var surface = SKSurface.Create(new SKImageInfo(nw, nh, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White); // JPEG has no alpha: flatten onto white
        using var img = SKImage.FromBitmap(src);
        canvas.DrawImage(img, new SKRect(0, 0, nw, nh), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var snap = surface.Snapshot();
        using var encoded = snap.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    /// <summary>
    /// An exact <paramref name="size"/>×<paramref name="size"/> JPEG: non-square art is cropped to its centre square,
    /// then scaled (up or down) to the size. For the JM21 player's album covers.
    /// </summary>
    public static byte[] SquareJpeg(byte[] data, int size, int quality = 88)
    {
        using var src = SKBitmap.Decode(data) ?? throw new InvalidDataException("Could not decode image.");
        int side = Math.Min(src.Width, src.Height);
        var crop = SKRect.Create((src.Width - side) / 2f, (src.Height - side) / 2f, side, side);
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White); // JPEG has no alpha: flatten onto white
        using var img = SKImage.FromBitmap(src);
        canvas.DrawImage(img, crop, new SKRect(0, 0, size, size), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var snap = surface.Snapshot();
        using var encoded = snap.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    public static string MimeType(byte[] data)
    {
        if (data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8) return "image/jpeg";
        if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50) return "image/png";
        if (data.Length > 12 && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P') return "image/webp";
        if (data.Length > 2 && data[0] == 'B' && data[1] == 'M') return "image/bmp";
        if (data.Length > 3 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F') return "image/gif";
        return "image/jpeg";
    }

    /// <summary>
    /// A 64-bit "what it looks like" fingerprint (difference hash): the same picture re-saved, resized or slightly
    /// recompressed gives (nearly) the same value. Null when the data isn't a readable image.
    /// </summary>
    public static ulong? LookFingerprint(byte[] data)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec == null) return null;
        using var src = SKBitmap.Decode(codec);
        if (src == null) return null;
        using var small = src.Resize(new SKImageInfo(9, 8, SKColorType.Gray8), new SKSamplingOptions(SKFilterMode.Linear));
        if (small == null) return null;
        ulong hash = 0;
        int bit = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++, bit++)
                if (small.GetPixel(x, y).Red < small.GetPixel(x + 1, y).Red) hash |= 1UL << bit;
        return hash;
    }

    /// <summary>True when two fingerprints are of what looks like the same picture.</summary>
    public static bool LooksAlike(ulong a, ulong b, int tolerance = 6) => (int)ulong.PopCount(a ^ b) <= tolerance;
}
