using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>One test per rule in SPEC §7.3.</summary>
public class ConversionRulesTests
{
    private static Track T(AudioCodec codec, int bits, int rate, string ext = ".flac") =>
        new() { Codec = codec, BitDepth = codec.IsLossless() ? bits : 0, SampleRate = rate, Path = @"C:\m\x" + ext, DurationMs = 60000, Size = 10_000_000 };

    private static ConversionProfile P(int bits = 16, int rate = 48000) => new() { MaxBitDepth = bits, MaxSampleRate = rate };

    // Rule 1: lossy is always copied as-is, never transcoded, even when above the limits.
    [Theory]
    [InlineData(AudioCodec.Mp3, ".mp3")]
    [InlineData(AudioCodec.Aac, ".m4a")]
    [InlineData(AudioCodec.Vorbis, ".ogg")]
    [InlineData(AudioCodec.Opus, ".opus")]
    public void Lossy_is_always_copied(AudioCodec codec, string ext)
    {
        var d = ConversionRules.Decide(T(codec, 0, 96000, ext), P(16, 44100));
        Assert.Equal(FileAction.Copy, d.Action);
        Assert.Equal(ext, d.OutExtension);
    }

    [Fact]
    public void Lossy_is_copied_even_if_not_in_pass_through_list()
    {
        var p = P();
        p.PassThrough.Clear();
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, ".mp3"), p).Action);
    }

    // Rule 2: lossless within limits in a pass-through format is copied.
    [Theory]
    [InlineData(AudioCodec.Flac, 16, 44100)]
    [InlineData(AudioCodec.Flac, 16, 48000)]
    [InlineData(AudioCodec.Alac, 16, 44100)]
    public void Lossless_within_limits_and_pass_through_is_copied(AudioCodec codec, int bits, int rate)
    {
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(codec, bits, rate, codec == AudioCodec.Alac ? ".m4a" : ".flac"), P()).Action);
    }

    // Rule 3: above the limits → converted to the target.
    [Theory]
    [InlineData(24, 96000, 16, 48000)]
    [InlineData(24, 88200, 16, 44100)]
    [InlineData(24, 192000, 16, 48000)]
    [InlineData(24, 176400, 16, 44100)]
    [InlineData(24, 48000, 16, 48000)]  // only bit depth too high
    [InlineData(16, 96000, 16, 48000)]  // only sample rate too high
    public void Above_limits_is_converted(int bits, int rate, int outBits, int outRate)
    {
        var d = ConversionRules.Decide(T(AudioCodec.Flac, bits, rate), P(16, 48000));
        Assert.Equal(FileAction.Convert, d.Action);
        Assert.Equal(AudioCodec.Flac, d.OutCodec);
        Assert.Equal(".flac", d.OutExtension);
        Assert.Equal(outBits, d.OutBitDepth);
        Assert.Equal(outRate, d.OutSampleRate);
    }

    // Rule 3: not a pass-through format → converted, even within limits, without reducing anything.
    [Theory]
    [InlineData(AudioCodec.Wav, ".wav")]
    [InlineData(AudioCodec.Aiff, ".aiff")]
    public void Lossless_not_in_pass_through_is_converted_at_same_quality(AudioCodec codec, string ext)
    {
        var d = ConversionRules.Decide(T(codec, 16, 44100, ext), P(24, 96000));
        Assert.Equal(FileAction.Convert, d.Action);
        Assert.Equal(16, d.OutBitDepth);
        Assert.Equal(44100, d.OutSampleRate);
    }

    [Fact]
    public void Flac_removed_from_pass_through_is_re_encoded()
    {
        var p = P(24, 96000);
        p.PassThrough.Remove(AudioCodec.Flac);
        var d = ConversionRules.Decide(T(AudioCodec.Flac, 16, 44100), p);
        Assert.Equal(FileAction.Convert, d.Action);
        Assert.Equal((16, 44100), (d.OutBitDepth, d.OutSampleRate));
    }

    [Fact]
    public void Alac_above_limits_becomes_flac()
    {
        var d = ConversionRules.Decide(T(AudioCodec.Alac, 24, 96000, ".m4a"), P(16, 48000));
        Assert.Equal((FileAction.Convert, AudioCodec.Flac, ".flac", 16, 48000), (d.Action, d.OutCodec, d.OutExtension, d.OutBitDepth, d.OutSampleRate));
    }

    // Rule 4: never upsample, never increase bit depth.
    [Theory]
    [InlineData(16, 32000, 24, 96000)]
    [InlineData(16, 22050, 24, 96000)]
    [InlineData(16, 44100, 24, 96000)]
    public void Never_upsamples_or_raises_bit_depth(int bits, int rate, int maxBits, int maxRate)
    {
        var d = ConversionRules.Decide(T(AudioCodec.Wav, bits, rate, ".wav"), P(maxBits, maxRate));
        Assert.Equal(bits, d.OutBitDepth);
        Assert.Equal(rate, d.OutSampleRate);
    }

    // Sample-rate mapping keeps the rate family, capped at the profile max.
    [Theory]
    [InlineData(88200, 48000, 44100)]
    [InlineData(176400, 48000, 44100)]
    [InlineData(352800, 48000, 44100)]
    [InlineData(96000, 48000, 48000)]
    [InlineData(192000, 48000, 48000)]
    [InlineData(384000, 48000, 48000)]
    [InlineData(88200, 44100, 44100)]
    [InlineData(96000, 44100, 44100)]   // no 48k-family rate fits under 44.1: fall back to the max
    [InlineData(48000, 44100, 44100)]
    [InlineData(192000, 96000, 96000)]  // max allows 96k: stay in the family at 96k
    [InlineData(176400, 96000, 88200)]
    [InlineData(352800, 88200, 88200)]
    [InlineData(192000, 88200, 48000)]
    [InlineData(44100, 96000, 44100)]   // never upsample
    [InlineData(32000, 44100, 32000)]
    public void Target_rate_keeps_family(int source, int max, int expected) =>
        Assert.Equal(expected, ConversionRules.TargetRate(source, max));

    [Fact]
    public void Signature_changes_only_when_the_outcome_for_the_file_changes()
    {
        var hi = T(AudioCodec.Flac, 24, 96000);
        var lo = T(AudioCodec.Flac, 16, 44100);
        string Sig(Track t, ConversionProfile p) => ConversionRules.Decide(t, p).Signature(CoverMode.KeepAsIs, 500);

        // Raising max from 16/48 to 24/96 changes the hi-res file but not the CD-quality one.
        Assert.NotEqual(Sig(hi, P(16, 48000)), Sig(hi, P(24, 96000)));
        Assert.Equal(Sig(lo, P(16, 48000)), Sig(lo, P(24, 96000)));

        // Cover resize setting is part of the signature.
        var d = ConversionRules.Decide(lo, P());
        Assert.NotEqual(d.Signature(CoverMode.KeepAsIs, 500), d.Signature(CoverMode.Resize, 500));
        Assert.NotEqual(d.Signature(CoverMode.Resize, 500), d.Signature(CoverMode.Resize, 800));
    }

    [Fact]
    public void Ffmpeg_args_use_soxr_triangular_dither_and_no_metadata()
    {
        var d = new FileDecision(FileAction.Convert, AudioCodec.Flac, 16, 48000, ".flac", "");
        var args = Converter.BuildArgs("in.flac", "out.flac", d);
        Assert.Contains("resampler=soxr", args);
        Assert.Contains("dither_method=triangular", args);
        Assert.Contains("osr=48000", args);
        Assert.Contains("-sample_fmt s16", args);
        Assert.Contains("-map_metadata -1", args);
        Assert.Contains("-c:a flac", args);

        var d24 = d with { OutBitDepth = 24, OutSampleRate = 96000 };
        var a24 = Converter.BuildArgs("in.flac", "out.flac", d24);
        Assert.Contains("-sample_fmt s32", a24);
        Assert.Contains("-bits_per_raw_sample 24", a24);
    }
}
