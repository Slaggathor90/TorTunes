using SkiaSharp;

namespace TorTunes.Core.Library;

/// <summary>An sRGB colour, 0–255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>
/// The main colour of an album cover, for tinting the player bar and the open album behind it.
/// Only the hue and a capped saturation are kept: the lightness is always fixed per theme (dark or light),
/// so text on the tint stays as readable as on the normal background whatever the cover looks like.
/// </summary>
public readonly record struct CoverTint(double Hue, double Saturation)
{
    /// <summary>Max saturation of a tint, so bright covers give a calm colour rather than a loud one.</summary>
    public const double MaxSaturation = 0.45;

    /// <summary>Dark-theme backgrounds stay at or below this relative luminance (white and accent text stay readable).</summary>
    public const double DarkMaxLuminance = 0.03;

    /// <summary>Light-theme backgrounds stay at or above this relative luminance (black and accent text stay readable).</summary>
    public const double LightMinLuminance = 0.75;

    /// <summary>Background for dark theme.</summary>
    public Rgb Dark() => Darken(0.15, DarkMaxLuminance);

    /// <summary>A slightly lighter edge line for dark theme.</summary>
    public Rgb DarkLine() => FromHsl(Hue, Saturation, 0.24);

    /// <summary>Background for light theme.</summary>
    public Rgb Light() => Lighten(0.92, LightMinLuminance);

    /// <summary>A slightly darker edge line for light theme.</summary>
    public Rgb LightLine() => FromHsl(Hue, Saturation, 0.82);

    private Rgb Darken(double l, double maxLum)
    {
        var c = FromHsl(Hue, Saturation, l);
        while (Luminance(c) > maxLum && l > 0.02) c = FromHsl(Hue, Saturation, l -= 0.01);
        return c;
    }

    private Rgb Lighten(double l, double minLum)
    {
        var c = FromHsl(Hue, Saturation, l);
        while (Luminance(c) < minLum && l < 0.99) c = FromHsl(Hue, Saturation, l += 0.01);
        return c;
    }

    /// <summary>
    /// Finds the main colour in RGBA pixels (4 bytes each). Pixels are grouped by hue and the group with the most
    /// colourful pixels wins, so a red cover with a little blue gives red, not a muddy mix of the two.
    /// Returns null for black-and-white or nearly grey covers: those keep the normal background.
    /// </summary>
    public static CoverTint? FromPixels(ReadOnlySpan<byte> rgba)
    {
        const int bins = 12;
        Span<double> weight = stackalloc double[bins];
        Span<double> sumR = stackalloc double[bins], sumG = stackalloc double[bins], sumB = stackalloc double[bins];
        double total = 0;
        int count = 0;

        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 128) continue; // transparent
            count++;
            var (h, s, l) = ToHsl(rgba[i], rgba[i + 1], rgba[i + 2]);
            // Colourful, mid-light pixels count most; near-black, near-white and grey ones hardly at all.
            double w = s * Math.Max(0, 1 - Math.Abs(l - 0.5) * 1.8);
            if (w <= 0) continue;
            int b = (int)(h / 360 * bins) % bins;
            weight[b] += w;
            sumR[b] += rgba[i] * w; sumG[b] += rgba[i + 1] * w; sumB[b] += rgba[i + 2] * w;
            total += w;
        }

        // Too little colour overall (e.g. a black-and-white photo with a tiny coloured logo): no tint.
        if (count == 0 || total / count < 0.06) return null;

        int best = 0;
        for (int b = 1; b < bins; b++) if (weight[b] > weight[best]) best = b;
        var (hue, sat, _) = ToHsl(
            (byte)Math.Round(sumR[best] / weight[best]),
            (byte)Math.Round(sumG[best] / weight[best]),
            (byte)Math.Round(sumB[best] / weight[best]));
        return new CoverTint(hue, Math.Min(sat, MaxSaturation));
    }

    /// <summary>Reads an image file (scaled down to 16×16) and finds its tint. Null if it can't be read or is grey.</summary>
    public static CoverTint? FromImageFile(string path)
    {
        try
        {
            using var src = SKBitmap.Decode(path);
            if (src == null) return null;
            using var small = src.Resize(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear));
            return small == null ? null : FromPixels(small.GetPixelSpan());
        }
        catch (Exception) { return null; }
    }

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    public static double Luminance(Rgb c)
    {
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static (double H, double S, double L) ToHsl(byte r8, byte g8, byte b8)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = d / (1 - Math.Abs(2 * l - 1));
        double h = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, Math.Min(1, s), l);
    }

    private static Rgb FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        return new Rgb(B(r + m), B(g + m), B(b + m));
    }
}
