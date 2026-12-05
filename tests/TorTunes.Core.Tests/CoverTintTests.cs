using TorTunes.Core.Library;
using Xunit;

namespace TorTunes.Core.Tests;

public class CoverTintTests
{
    private static byte[] Pixels(params (byte R, byte G, byte B, int Count)[] runs)
    {
        var list = new List<byte>();
        foreach (var (r, g, b, n) in runs)
            for (int i = 0; i < n; i++) list.AddRange([r, g, b, 255]);
        return list.ToArray();
    }

    [Fact]
    public void Red_cover_gives_a_red_tint()
    {
        var tint = CoverTint.FromPixels(Pixels((200, 30, 30, 256)));
        Assert.NotNull(tint);
        var dark = tint.Value.Dark();
        Assert.True(dark.R > dark.G && dark.R > dark.B);
    }

    [Fact]
    public void Grey_cover_gives_no_tint()
    {
        Assert.Null(CoverTint.FromPixels(Pixels((128, 128, 128, 200), (20, 20, 20, 56))));
    }

    [Fact]
    public void Black_and_white_cover_with_tiny_logo_gives_no_tint()
    {
        Assert.Null(CoverTint.FromPixels(Pixels((240, 240, 240, 120), (10, 10, 10, 132), (220, 30, 30, 4))));
    }

    [Fact]
    public void Main_colour_wins_over_a_smaller_one_instead_of_mixing()
    {
        // Mostly teal with some yellow: the tint is teal, not a green blend of both.
        var tint = CoverTint.FromPixels(Pixels((31, 94, 99, 180), (233, 216, 166, 76)));
        Assert.NotNull(tint);
        Assert.InRange(tint.Value.Hue, 170, 200);
    }

    [Fact]
    public void Transparent_pixels_are_ignored()
    {
        var px = Pixels((30, 60, 200, 100));
        var withClear = px.Concat(Enumerable.Repeat(new byte[] { 255, 0, 0, 0 }, 300).SelectMany(b => b)).ToArray();
        Assert.InRange(CoverTint.FromPixels(withClear)!.Value.Hue, 200, 250);
    }

    [Fact]
    public void Reads_an_image_file_and_survives_a_broken_one()
    {
        var dir = Directory.CreateTempSubdirectory("tint");
        try
        {
            var png = Path.Combine(dir.FullName, "cover.png");
            using (var bmp = new SkiaSharp.SKBitmap(64, 64))
            {
                bmp.Erase(new SkiaSharp.SKColor(30, 60, 200));
                using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(png, data.ToArray());
            }
            Assert.InRange(CoverTint.FromImageFile(png)!.Value.Hue, 200, 250);

            var junk = Path.Combine(dir.FullName, "junk.jpg");
            File.WriteAllText(junk, "not an image");
            Assert.Null(CoverTint.FromImageFile(junk));
            Assert.Null(CoverTint.FromImageFile(Path.Combine(dir.FullName, "missing.jpg")));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Saturation_is_capped()
    {
        var tint = CoverTint.FromPixels(Pixels((0, 255, 0, 256)));
        Assert.True(tint!.Value.Saturation <= CoverTint.MaxSaturation);
    }

    [Theory]
    [InlineData(0)] [InlineData(30)] [InlineData(60)] [InlineData(90)] [InlineData(120)] [InlineData(180)]
    [InlineData(210)] [InlineData(240)] [InlineData(270)] [InlineData(300)] [InlineData(330)]
    public void Tints_keep_text_readable_for_every_hue(double hue)
    {
        var tint = new CoverTint(hue, CoverTint.MaxSaturation);
        Assert.True(CoverTint.Luminance(tint.Dark()) <= CoverTint.DarkMaxLuminance);
        Assert.True(CoverTint.Luminance(tint.Light()) >= CoverTint.LightMinLuminance);
        // Contrast of the dark-theme accent text (#F08A5D) on the dark tint is at least 4.5:1.
        double accent = CoverTint.Luminance(new Rgb(0xF0, 0x8A, 0x5D));
        Assert.True((accent + 0.05) / (CoverTint.Luminance(tint.Dark()) + 0.05) >= 4.5);
        // And of the light-theme accent text (#9C3A12) on the light tint.
        double accentLight = CoverTint.Luminance(new Rgb(0x9C, 0x3A, 0x12));
        Assert.True((CoverTint.Luminance(tint.Light()) + 0.05) / (accentLight + 0.05) >= 4.5);
    }
}
