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

public class SquareJpegTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData(800, 400)]
    [InlineData(300, 300)] // small art is scaled up to the exact size too
    public void SquareJpeg_gives_an_exact_square(int w, int h)
    {
        var png = _dir.Sub($"r{w}x{h}.png");
        TestAudio.Run(TestAudio.Ffmpeg, $"-hide_banner -loglevel error -y -f lavfi -i color=c=green:s={w}x{h} -frames:v 1 \"{png}\"");
        var jpg = TorTunes.Core.Audio.ImageTools.SquareJpeg(File.ReadAllBytes(png), 600);
        Assert.Equal((600, 600), TorTunes.Core.Audio.ImageTools.Size(jpg));
        Assert.Equal("image/jpeg", TorTunes.Core.Audio.ImageTools.MimeType(jpg));
    }
}
