using System.Text.Json.Serialization;
using TorTunes.Core.Models;

namespace TorTunes.Sync.Models;

/// <summary>Which songs a rule is about.</summary>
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
/// One line of a preset's conversion rules: "songs like <see cref="Source"/> <see cref="When"/> this limit → copy, or convert to this".
/// Rules are read top to bottom and the first that fits a song is used; a song no rule fits is copied as it is.
/// </summary>
public sealed class ConversionRule
{
    public RuleSource Source { get; set; } = RuleSource.AnyLossless;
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

    [JsonIgnore] public bool SourceIsLossy => Source == RuleSource.Lossy;

    public ConversionRule Clone() => (ConversionRule)MemberwiseClone();

    public bool SourceMatches(AudioCodec c) => Source switch
    {
        RuleSource.Flac => c == AudioCodec.Flac,
        RuleSource.Alac => c == AudioCodec.Alac,
        RuleSource.Wav => c == AudioCodec.Wav,
        RuleSource.Aiff => c == AudioCodec.Aiff,
        RuleSource.FlacOrAlac => c is AudioCodec.Flac or AudioCodec.Alac,
        RuleSource.WavOrAiff => c is AudioCodec.Wav or AudioCodec.Aiff,
        RuleSource.AnyLossless => c.IsLossless(),
        _ => c.IsLossy(),
    };

    public bool Matches(Track t)
    {
        if (!SourceMatches(t.Codec)) return false;
        if (When == RuleWhen.Any) return true;
        bool within = SourceIsLossy
            ? t.Bitrate <= MaxBitrate
            : t.BitDepth <= MaxBitDepth && t.SampleRate <= MaxSampleRate;
        return When == RuleWhen.UpTo ? within : !within;
    }

    // ---- words shown in the rule editor (shared by the Windows and Mac screens) ----

    public static string SourceText(RuleSource s) => s switch
    {
        RuleSource.Flac => "FLAC", RuleSource.Alac => "ALAC", RuleSource.Wav => "WAV", RuleSource.Aiff => "AIFF",
        RuleSource.FlacOrAlac => "FLAC or ALAC", RuleSource.WavOrAiff => "WAV or AIFF", RuleSource.AnyLossless => "Any lossless",
        _ => "MP3, AAC, Ogg, Opus",
    };
    public static string WhenText(RuleWhen w) => w switch { RuleWhen.UpTo => "up to", RuleWhen.Above => "above", _ => "any" };
    public static string QualityText(int bits, int rate) => $"{bits}-bit / {rate / 1000.0:0.#} kHz";
    public static string BitrateText(int kbps) => $"{kbps} kbps";
    public static string CoverText(int px) => px < 0 ? "like the preset" : px == 0 ? "Keep as is" : $"Resize to {px} px";

    public string LimitText => SourceIsLossy ? BitrateText(MaxBitrate) : QualityText(MaxBitDepth, MaxSampleRate);
    public string OutQualityText => Format.IsLossy() ? BitrateText(OutBitrate) : QualityText(OutBitDepth, OutSampleRate);

    /// <summary>The rule as one sentence, for the preset's summary line and the log.</summary>
    public string Describe()
    {
        var left = SourceText(Source) + (When == RuleWhen.Any ? "" : $" {WhenText(When)} {LimitText}");
        var right = Action == RuleAction.Copy ? "copy as it is" : $"convert to {Format.Label()} {OutQualityText}";
        return $"{left} → {right}";
    }

    public static readonly (int Bits, int Rate)[] QualityChoices =
        [(16, 44100), (16, 48000), (24, 44100), (24, 48000), (24, 88200), (24, 96000), (24, 176400), (24, 192000)];
    public static readonly int[] BitrateChoices = [96, 128, 160, 192, 256, 320];
    public static readonly int[] CoverChoices = [-1, 0, 500, 1000];
}
