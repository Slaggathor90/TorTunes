using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum FileAction { Copy, Convert }

/// <summary>What happens to one master under a profile.</summary>
public sealed record FileDecision(FileAction Action, AudioCodec OutCodec, int OutBitDepth, int OutSampleRate, string OutExtension, string Reason,
    int OutBitrate = 0, int CoverMaxPx = -1)
{
    /// <summary>
    /// Identifies the outcome for this file. When a profile change alters it, the file is re-encoded;
    /// profile changes that don't affect a file leave it alone (SPEC §7.4).
    /// FLAC outcomes keep the exact text they always had, so existing synced files aren't re-done.
    /// </summary>
    public string Signature(CoverMode cover, int coverMaxPx)
    {
        int px = EffectiveCoverPx(cover, coverMaxPx);
        return Action == FileAction.Copy
            ? $"copy|cover:{px}"
            : $"convert|{OutCodec}|{OutBitDepth}|{OutSampleRate}|cover:{px}" + (OutBitrate > 0 ? $"|{OutBitrate}k" : "");
    }

    /// <summary>The cover size for this file: the rule's own choice if it has one, else the preset's (0 = keep as is).</summary>
    public int EffectiveCoverPx(CoverMode cover, int coverMaxPx) => CoverMaxPx >= 0 ? CoverMaxPx : cover == CoverMode.Resize ? coverMaxPx : 0;

    public string Label => Action == FileAction.Copy ? "Copy"
        : OutBitrate > 0 ? $"{OutCodec.ToString().ToUpperInvariant()} {OutBitrate} kbps"
        : $"{OutCodec.ToString().ToUpperInvariant()} {OutBitDepth}/{OutSampleRate / 1000.0:0.#}";
}

/// <summary>The conversion rules of SPEC §7.3, applied per file.</summary>
public static class ConversionRules
{
    private static readonly int[] Family441 = [44100, 88200, 176400, 352800, 705600];
    private static readonly int[] Family48 = [48000, 96000, 192000, 384000, 768000];

    /// <summary>Highest sample rate written to MP3 and AAC (LAME stops at 48 kHz).</summary>
    public const int LossyMaxSampleRate = 48000;

    public static FileDecision Decide(Track t, ConversionProfile p)
    {
        if (p.Rules.Count == 0) return DecideFromLimits(t, p);

        var ext = Path.GetExtension(t.Path).ToLowerInvariant();
        for (int i = 0; i < p.Rules.Count; i++)
        {
            var r = p.Rules[i];
            if (!r.Matches(t)) continue;
            if (r.Action == RuleAction.Copy)
                return new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, ext, $"Rule {i + 1}: copied as-is");
            return ConvertTo(t, r, $"Rule {i + 1}: {r.Describe()}");
        }
        return new FileDecision(FileAction.Copy, t.Codec, t.BitDepth, t.SampleRate, ext, "No rule fits: copied as-is");
    }

    /// <summary>Never upsamples: the output is never higher in bit depth, sample rate or bit rate than the song or the rule's own limit.</summary>
    private static FileDecision ConvertTo(Track t, ConversionRule r, string reason)
    {
        var codec = r.Format.ToCodec();
        if (r.Format.IsLossy())
        {
            int rate = TargetRate(t.SampleRate, LossyMaxSampleRate);
            int kbps = t.Codec.IsLossy() && t.Bitrate > 0 ? Math.Min(r.OutBitrate, t.Bitrate) : r.OutBitrate;
            return new FileDecision(FileAction.Convert, codec, 0, rate, r.Format.Extension(), reason, OutBitrate: kbps, CoverMaxPx: r.CoverMaxPx);
        }
        int bits = Math.Min(t.BitDepth > 0 ? t.BitDepth : 16, r.OutBitDepth);
        return new FileDecision(FileAction.Convert, codec, bits, TargetRate(t.SampleRate, r.OutSampleRate), r.Format.Extension(), reason);
    }

    /// <summary>The original behaviour: only the limits and the pass-through list (presets saved before rules existed).</summary>
    private static FileDecision DecideFromLimits(Track t, ConversionProfile p)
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
