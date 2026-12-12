using System.Text.Json.Serialization;
using TorTunes.Core.Models;

namespace TorTunes.Sync.Models;

/// <summary>The first version of rules picked one of these. Rules now hold a list of formats (<see cref="ConversionRule.Formats"/>); this is only read from presets saved before that.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleSource { Flac, Alac, Wav, Aiff, FlacOrAlac, WavOrAiff, AnyLossless, Lossy }

/// <summary>"up to" and "above" compare against the limit; "any" ignores it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleWhen { UpTo, Above, Any }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleAction { Copy, Convert }

/// <summary>What a rule can convert to. FLAC and ALAC are lossless; MP3 and AAC are lossy.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputFormat { Flac, Alac, Mp3, Aac }

public static class OutputFormats
{
    public static bool IsLossy(this OutputFormat f) => f is OutputFormat.Mp3 or OutputFormat.Aac;
    public static AudioCodec ToCodec(this OutputFormat f) => f switch
    {
        OutputFormat.Alac => AudioCodec.Alac, OutputFormat.Mp3 => AudioCodec.Mp3, OutputFormat.Aac => AudioCodec.Aac, _ => AudioCodec.Flac,
    };
    public static string Extension(this OutputFormat f) => f switch { OutputFormat.Flac => ".flac", OutputFormat.Mp3 => ".mp3", _ => ".m4a" };
    public static string Label(this OutputFormat f) => f.ToString().ToUpperInvariant();
}

/// <summary>
/// One line of a preset's conversion rules: "songs in these formats, up to/above this limit → copy, or convert to this".
/// Rules are read top to bottom and the first that fits a song is used; a song no rule fits is copied as it is.
/// </summary>
public sealed class ConversionRule
{
    public static readonly AudioCodec[] LosslessFormats = [AudioCodec.Flac, AudioCodec.Alac, AudioCodec.Wav, AudioCodec.Aiff];
    public static readonly AudioCodec[] LossyFormats = [AudioCodec.Mp3, AudioCodec.Aac, AudioCodec.Vorbis, AudioCodec.Opus];

    /// <summary>Which formats the rule is about, by name (Flac, Alac, Wav, Aiff, Mp3, Aac, Vorbis, Opus). A rule is about lossless or lossy songs, not both.</summary>
    public List<string> Formats { get; set; } = [];
    /// <summary>Only in presets saved by the first version of rules; <see cref="Formats"/> wins when it has anything in it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleSource? Source { get; set; }

    public RuleWhen When { get; set; } = RuleWhen.Any;
    /// <summary>The limit for lossless songs (used when <see cref="When"/> isn't Any).</summary>
    public int MaxBitDepth { get; set; } = 16;
    public int MaxSampleRate { get; set; } = 44100;
    /// <summary>The limit for lossy songs, in kbps.</summary>
    public int MaxBitrate { get; set; } = 256;

    public RuleAction Action { get; set; } = RuleAction.Copy;
    public OutputFormat Format { get; set; } = OutputFormat.Flac;
    /// <summary>Lossless output (FLAC, ALAC): never higher than this, and never higher than the song itself.</summary>
    public int OutBitDepth { get; set; } = 16;
    public int OutSampleRate { get; set; } = 44100;
    /// <summary>Lossy output (MP3, AAC), in kbps. Never higher than the song's own bit rate if that is lossy.</summary>
    public int OutBitrate { get; set; } = 256;
    /// <summary>Cover art in converted lossy copies: -1 = like the preset's setting, 0 = keep as is, above 0 = resize to this many px.</summary>
    public int CoverMaxPx { get; set; } = -1;

    public ConversionRule Clone()
    {
        var c = (ConversionRule)MemberwiseClone();
        c.Formats = [.. Formats];
        return c;
    }

    /// <summary>The formats this rule is about (from <see cref="Formats"/>, or from an older preset's <see cref="Source"/>).</summary>
    public List<AudioCodec> FormatList()
    {
        if (Formats.Count > 0)
            return Formats.Select(n => Enum.TryParse<AudioCodec>(n, ignoreCase: true, out var c) ? c : AudioCodec.Unknown).Where(c => c != AudioCodec.Unknown).Distinct().ToList();
        return Source switch
        {
            RuleSource.Flac => [AudioCodec.Flac],
            RuleSource.Alac => [AudioCodec.Alac],
            RuleSource.Wav => [AudioCodec.Wav],
            RuleSource.Aiff => [AudioCodec.Aiff],
            RuleSource.FlacOrAlac => [AudioCodec.Flac, AudioCodec.Alac],
            RuleSource.WavOrAiff => [AudioCodec.Wav, AudioCodec.Aiff],
            RuleSource.AnyLossless => [.. LosslessFormats],
            RuleSource.Lossy => [.. LossyFormats],
            _ => [],
        };
    }

    public void SetFormats(IEnumerable<AudioCodec> formats)
    {
        Formats = formats.Distinct().Select(c => c.ToString()).ToList();
        Source = null;
    }

    /// <summary>The rule is about lossy songs (so its limit is a bit rate).</summary>
    [JsonIgnore] public bool SourceIsLossy { get { var l = FormatList(); return l.Count > 0 && l.All(c => c.IsLossy()); } }

    public bool Matches(Track t)
    {
        if (!FormatList().Contains(t.Codec)) return false;
        if (When == RuleWhen.Any) return true;
        // Each song is measured the way its own kind is: lossless by bit depth and sample rate, lossy by bit rate.
        bool within = t.Codec.IsLossy()
            ? t.Bitrate <= MaxBitrate
            : t.BitDepth <= MaxBitDepth && t.SampleRate <= MaxSampleRate;
        return When == RuleWhen.UpTo ? within : !within;
    }

    // ---- words shown in the rule editor (shared by the Windows and Mac screens) ----

    public static string FormatName(AudioCodec c) => c switch
    {
        AudioCodec.Vorbis => "Ogg", AudioCodec.Opus => "Opus", _ => c.ToString().ToUpperInvariant(),
    };

    /// <summary>"FLAC or ALAC", "FLAC, ALAC or WAV", "Any lossless", "Any lossy".</summary>
    public static string FormatsText(IEnumerable<AudioCodec> formats)
    {
        var set = formats.Distinct().ToList();
        if (set.Count == 0) return "no format";
        if (LosslessFormats.All(set.Contains) && set.All(LosslessFormats.Contains)) return "Any lossless";
        if (LossyFormats.All(set.Contains) && set.All(LossyFormats.Contains)) return "Any lossy";
        var names = LosslessFormats.Concat(LossyFormats).Where(set.Contains).Select(FormatName).ToList();
        return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " or " + names[^1];
    }
    public string FormatsText() => FormatsText(FormatList());

    public static string WhenText(RuleWhen w) => w switch { RuleWhen.UpTo => "up to", RuleWhen.Above => "above", _ => "any" };
    public static string QualityText(int bits, int rate) => $"{bits}-bit / {RateText(rate)}";
    public static string RateText(int rate) => $"{rate / 1000.0:0.#} kHz";
    public static string BitrateText(int kbps) => $"{kbps} kbps";
    public static string CoverText(int px) => px < 0 ? "like the preset" : px == 0 ? "Keep as is" : $"Resize to {px} px";

    public string LimitText => SourceIsLossy ? BitrateText(MaxBitrate) : QualityText(MaxBitDepth, MaxSampleRate);
    public string OutQualityText => Format.IsLossy() ? BitrateText(OutBitrate) : QualityText(OutBitDepth, OutSampleRate);

    /// <summary>The rule as one sentence, for the preset's summary line and the log.</summary>
    public string Describe()
    {
        var left = FormatsText() + (When == RuleWhen.Any ? "" : $" {WhenText(When)} {LimitText}");
        var right = Action == RuleAction.Copy ? "copy as it is" : $"convert to {Format.Label()} {OutQualityText}";
        return $"{left} → {right}";
    }

    public static readonly int[] BitDepthChoices = [16, 24];
    public static readonly int[] SampleRateChoices = [44100, 48000, 88200, 96000, 176400, 192000];
    public static readonly int[] BitrateChoices = [96, 128, 160, 192, 256, 320];
    public static readonly int[] CoverChoices = [-1, 0, 500, 1000];
}
