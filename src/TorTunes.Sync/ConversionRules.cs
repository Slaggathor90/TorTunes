using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum FileAction { Copy, Convert }

/// <summary>What happens to one master under a profile.</summary>
public sealed record FileDecision(FileAction Action, AudioCodec OutCodec, int OutBitDepth, int OutSampleRate, string OutExtension, string Reason)
{
    /// <summary>
    /// Identifies the outcome for this file. When a profile change alters it, the file is re-encoded;
    /// profile changes that don't affect a file leave it alone (SPEC §7.4).
    /// </summary>
    public string Signature(CoverMode cover, int coverMaxPx) =>
        Action == FileAction.Copy
            ? $"copy|cover:{(cover == CoverMode.Resize ? coverMaxPx : 0)}"
            : $"convert|{OutCodec}|{OutBitDepth}|{OutSampleRate}|cover:{(cover == CoverMode.Resize ? coverMaxPx : 0)}";

    public string Label => Action == FileAction.Copy ? "Copy" : $"{OutCodec.ToString().ToUpperInvariant()} {OutBitDepth}/{OutSampleRate / 1000.0:0.#}";
}

/// <summary>The conversion rules of SPEC §7.3, applied per file.</summary>
public static class ConversionRules
{
    private static readonly int[] Family441 = [44100, 88200, 176400, 352800, 705600];
    private static readonly int[] Family48 = [48000, 96000, 192000, 384000, 768000];

    public static FileDecision Decide(Track t, ConversionProfile p)
    {
        var ext = Path.GetExtension(t.Path).ToLowerInvariant();

        // Rule 1: lossy sources are always copied as-is, never transcoded.
        if (t.Codec.IsLossy())
            return new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, ext, "Lossy: copied as-is");

        if (!t.Codec.IsLossless())
            return new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, ext, "Unknown format: copied as-is");

        bool withinLimits = t.BitDepth <= p.MaxBitDepth && t.SampleRate <= p.MaxSampleRate;
        bool passThrough = p.PassThrough.Contains(t.Codec);

        // Rule 2: lossless, within limits, in a pass-through format.
        if (withinLimits && passThrough)
            return new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, ext, "Within limits: copied as-is");

        // Rule 3 + 4: convert, never raising bit depth or sample rate.
        int bits = Math.Min(t.BitDepth > 0 ? t.BitDepth : 16, p.MaxBitDepth);
        int rate = TargetRate(t.SampleRate, p.MaxSampleRate);
        var reason = !passThrough && withinLimits ? $"{t.Codec} is not a pass-through format" : "Above the profile's limits";
        return new FileDecision(FileAction.Convert, p.TargetFormat, bits, rate, ".flac", reason);
    }

    /// <summary>
    /// Keeps the rate family: the highest rate in the source's family (44.1k or 48k multiples) that is no higher
    /// than the source or the profile max. Only if no rate in the family fits does it fall back to the max itself.
    /// Never upsamples.
    /// </summary>
    public static int TargetRate(int source, int max)
    {
        if (source <= 0) return max;
        if (source <= max) return source;
        int[]? family = Family441.Contains(source) ? Family441 : Family48.Contains(source) ? Family48 : null;
        if (family != null)
        {
            var fit = family.Where(r => r <= max && r <= source).DefaultIfEmpty(0).Max();
            if (fit > 0) return fit;
        }
        return max;
    }
}
