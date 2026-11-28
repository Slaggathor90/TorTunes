using SkiaSharp;
using TorTunes.Core.Audio;

namespace TorTunes.Core.Tests;

public class ImageLookTests
{
    /// <summary>A simple "cover": a gradient with a dark block, optionally mirrored.</summary>
    private static byte[] Cover(int size, bool mirrored = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        var c = surface.Canvas;
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(size, size),
            mirrored ? [SKColors.Navy, SKColors.Orange] : [SKColors.Orange, SKColors.Navy], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        c.DrawRect(0, 0, size, size, paint);
        using var block = new SKPaint { Color = SKColors.Black };
        var x = mirrored ? size * 0.6f : size * 0.1f;
        c.DrawRect(x, size * 0.2f, size * 0.3f, size * 0.5f, block);
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void Same_picture_resized_and_recompressed_looks_alike()
    {
        var a = ImageTools.LookFingerprint(Cover(500))!.Value;
        var b = ImageTools.LookFingerprint(ImageTools.FitJpeg(Cover(500), 250, quality: 60))!.Value;
        Assert.True(ImageTools.LooksAlike(a, b));
    }

    [Fact]
    public void Different_picture_does_not_look_alike()
    {
        var a = ImageTools.LookFingerprint(Cover(250))!.Value;
        var b = ImageTools.LookFingerprint(Cover(250, mirrored: true))!.Value;
        Assert.False(ImageTools.LooksAlike(a, b));
    }

    [Fact]
    public void Not_an_image_has_no_fingerprint() => Assert.Null(ImageTools.LookFingerprint([1, 2, 3, 4]));
}
