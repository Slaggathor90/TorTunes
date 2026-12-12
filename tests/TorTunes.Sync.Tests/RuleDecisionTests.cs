using System.Text.Json;
using TorTunes.Core.Models;
using TorTunes.Core.Tests;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

public class RuleDecisionTests
{
    private static Track T(AudioCodec codec, int bits, int rate, int kbps = 0, string ext = ".flac") =>
        new() { Path = "/m/a" + ext, Codec = codec, BitDepth = bits, SampleRate = rate, Bitrate = kbps };

    private static ConversionProfile P(params ConversionRule[] rules) => new() { Rules = [.. rules] };

    private static ConversionRule Copy(RuleSource s, RuleWhen w = RuleWhen.Any, int bits = 16, int rate = 44100, int kbps = 256) =>
        new() { Source = s, When = w, MaxBitDepth = bits, MaxSampleRate = rate, MaxBitrate = kbps, Action = RuleAction.Copy };

    private static ConversionRule To(RuleSource s, OutputFormat f, RuleWhen w = RuleWhen.Any, int bits = 16, int rate = 44100,
        int outBits = 16, int outRate = 44100, int outKbps = 256, int cover = -1) =>
        new() { Source = s, When = w, MaxBitDepth = bits, MaxSampleRate = rate, Action = RuleAction.Convert, Format = f,
                OutBitDepth = outBits, OutSampleRate = outRate, OutBitrate = outKbps, CoverMaxPx = cover };

    [Theory]
    [InlineData(AudioCodec.Flac, 16, 44100)]
    [InlineData(AudioCodec.Flac, 24, 96000)]
    [InlineData(AudioCodec.Flac, 24, 48000)]
    [InlineData(AudioCodec.Alac, 16, 44100)]
    [InlineData(AudioCodec.Alac, 24, 192000)]
    [InlineData(AudioCodec.Wav, 16, 44100)]
    [InlineData(AudioCodec.Wav, 24, 96000)]
    [InlineData(AudioCodec.Aiff, 16, 48000)]
    [InlineData(AudioCodec.Mp3, 0, 44100)]
    [InlineData(AudioCodec.Aac, 0, 48000)]
    [InlineData(AudioCodec.Opus, 0, 48000)]
    public void An_older_preset_shown_as_rules_behaves_exactly_the_same(AudioCodec codec, int bits, int rate)
    {
        var ext = codec is AudioCodec.Alac or AudioCodec.Aac ? ".m4a" : "." + codec.ToString().ToLowerInvariant();
        var t = T(codec, bits, rate, ext: ext);
        foreach (var (maxBits, maxRate) in new[] { (16, 44100), (16, 48000), (24, 96000) })
            foreach (var pass in new[] { new List<AudioCodec> { AudioCodec.Flac, AudioCodec.Alac }, [AudioCodec.Flac], [AudioCodec.Wav, AudioCodec.Aiff, AudioCodec.Flac], [] })
            {
                var old = new ConversionProfile { MaxBitDepth = maxBits, MaxSampleRate = maxRate, PassThrough = pass };
                var asRules = new ConversionProfile { MaxBitDepth = maxBits, MaxSampleRate = maxRate, PassThrough = pass, Rules = old.EffectiveRules() };
                var a = ConversionRules.Decide(t, old);
                var b = ConversionRules.Decide(t, asRules);
                Assert.Equal((a.Action, a.OutCodec, a.OutBitDepth, a.OutSampleRate, a.OutExtension), (b.Action, b.OutCodec, b.OutBitDepth, b.OutSampleRate, b.OutExtension));
                Assert.Equal(a.Signature(CoverMode.KeepAsIs, 500), b.Signature(CoverMode.KeepAsIs, 500));
            }
    }

    [Fact]
    public void The_first_rule_that_fits_wins_and_a_song_no_rule_fits_is_copied()
    {
        var p = P(Copy(RuleSource.FlacOrAlac, RuleWhen.UpTo, 16, 44100), To(RuleSource.AnyLossless, OutputFormat.Aac));
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(AudioCodec.Flac, 16, 44100), p).Action);
        var hi = ConversionRules.Decide(T(AudioCodec.Flac, 24, 96000), p);
        Assert.Equal((FileAction.Convert, AudioCodec.Aac, ".m4a"), (hi.Action, hi.OutCodec, hi.OutExtension));
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, 320, ".mp3"), p).Action); // no rule for lossy
    }

    [Fact]
    public void Above_and_up_to_split_on_either_bit_depth_or_sample_rate()
    {
        var p = P(To(RuleSource.AnyLossless, OutputFormat.Flac, RuleWhen.Above, 16, 48000), Copy(RuleSource.AnyLossless));
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(AudioCodec.Flac, 16, 48000), p).Action);
        Assert.Equal(FileAction.Convert, ConversionRules.Decide(T(AudioCodec.Flac, 24, 44100), p).Action);
        Assert.Equal(FileAction.Convert, ConversionRules.Decide(T(AudioCodec.Flac, 16, 96000), p).Action);
    }

    [Fact]
    public void Lossy_songs_are_compared_by_bit_rate()
    {
        var p = P(To(RuleSource.Lossy, OutputFormat.Aac, RuleWhen.Above, outKbps: 192), Copy(RuleSource.Lossy));
        p.Rules[0].MaxBitrate = 256;
        Assert.Equal(FileAction.Copy, ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, 256, ".mp3"), p).Action);
        var d = ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, 320, ".mp3"), p);
        Assert.Equal((FileAction.Convert, AudioCodec.Aac, 192), (d.Action, d.OutCodec, d.OutBitrate));
    }

    [Fact]
    public void Nothing_is_ever_upsampled()
    {
        // Lossless to lossless: never more bits or a higher rate than the song.
        var lossless = ConversionRules.Decide(T(AudioCodec.Flac, 16, 44100), P(To(RuleSource.AnyLossless, OutputFormat.Alac, outBits: 24, outRate: 192000)));
        Assert.Equal((16, 44100, ".m4a"), (lossless.OutBitDepth, lossless.OutSampleRate, lossless.OutExtension));

        // Lossy to lossy: never a higher bit rate than the song already has.
        var lossy = ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, 128, ".mp3"), P(To(RuleSource.Lossy, OutputFormat.Aac, outKbps: 320)));
        Assert.Equal(128, lossy.OutBitrate);

        // Lossless to lossy: MP3 and AAC stop at 48 kHz, in the song's own rate family.
        Assert.Equal(48000, ConversionRules.Decide(T(AudioCodec.Flac, 24, 96000), P(To(RuleSource.AnyLossless, OutputFormat.Mp3))).OutSampleRate);
        Assert.Equal(44100, ConversionRules.Decide(T(AudioCodec.Flac, 24, 176400), P(To(RuleSource.AnyLossless, OutputFormat.Aac))).OutSampleRate);
        Assert.Equal(0, ConversionRules.Decide(T(AudioCodec.Flac, 24, 96000), P(To(RuleSource.AnyLossless, OutputFormat.Mp3))).OutBitDepth);
    }

    [Fact]
    public void FLAC_signatures_keep_their_old_text_so_existing_cards_are_not_redone()
    {
        var d = ConversionRules.Decide(T(AudioCodec.Flac, 24, 96000), new ConversionProfile { MaxBitDepth = 16, MaxSampleRate = 48000 });
        Assert.Equal("convert|Flac|16|48000|cover:0", d.Signature(CoverMode.KeepAsIs, 500));
        Assert.Equal("convert|Flac|16|48000|cover:500", d.Signature(CoverMode.Resize, 500));
        Assert.Equal("copy|cover:0", ConversionRules.Decide(T(AudioCodec.Mp3, 0, 44100, 320, ".mp3"), new ConversionProfile()).Signature(CoverMode.KeepAsIs, 500));
    }

    [Fact]
    public void Signatures_tell_formats_bit_rates_and_cover_sizes_apart()
    {
        string Sig(ConversionRule r, CoverMode cm = CoverMode.KeepAsIs) =>
            ConversionRules.Decide(T(AudioCodec.Flac, 24, 96000), P(r)).Signature(cm, 500);
        var aac192 = To(RuleSource.AnyLossless, OutputFormat.Aac, outKbps: 192);
        Assert.NotEqual(Sig(aac192), Sig(To(RuleSource.AnyLossless, OutputFormat.Aac, outKbps: 128)));
        Assert.NotEqual(Sig(aac192), Sig(To(RuleSource.AnyLossless, OutputFormat.Mp3, outKbps: 192)));
        Assert.NotEqual(Sig(aac192), Sig(To(RuleSource.AnyLossless, OutputFormat.Aac, outKbps: 192, cover: 300)));
        // A rule's own cover choice beats the preset's; "like the preset" follows it.
        Assert.Equal(Sig(To(RuleSource.AnyLossless, OutputFormat.Aac, outKbps: 192, cover: 500)), Sig(aac192, CoverMode.Resize));
    }

    [Fact]
    public void Ffmpeg_args_per_output_format()
    {
        string Args(OutputFormat f, int bits = 16, int kbps = 192)
        {
            var d = ConversionRules.Decide(T(AudioCodec.Flac, bits, 44100), P(To(RuleSource.AnyLossless, f, outBits: bits, outKbps: kbps)));
            return Converter.BuildArgs("in.flac", "out" + d.OutExtension, d);
        }
        Assert.Contains("-c:a libmp3lame -b:a 192k", Args(OutputFormat.Mp3));
        Assert.Contains("-c:a aac -b:a 192k", Args(OutputFormat.Aac));
        Assert.DoesNotContain("-sample_fmt", Args(OutputFormat.Aac));
        var alac24 = Args(OutputFormat.Alac, 24);
        Assert.Contains("-c:a alac", alac24);
        Assert.Contains("-sample_fmt s32p", alac24);
        Assert.Contains("-bits_per_raw_sample 24", alac24);
        Assert.Contains("-sample_fmt s16p", Args(OutputFormat.Alac));
        Assert.Contains("-c:a flac", Args(OutputFormat.Flac));
    }

    [Fact]
    public void Rules_survive_saving_and_old_presets_without_rules_still_load()
    {
        var preset = new Preset { Profile = P(Copy(RuleSource.FlacOrAlac, RuleWhen.UpTo, 24, 96000), To(RuleSource.Lossy, OutputFormat.Mp3, RuleWhen.Above, outKbps: 192, cover: 500)) };
        var json = JsonSerializer.Serialize(preset, SyncStore.Json);
        Assert.Contains("\"FlacOrAlac\"", json); // words, not numbers: survives reordering the code
        var back = JsonSerializer.Deserialize<Preset>(json, SyncStore.Json)!;
        Assert.Equal(2, back.Profile.Rules.Count);
        Assert.Equal((RuleSource.Lossy, RuleWhen.Above, OutputFormat.Mp3, 192, 500),
            (back.Profile.Rules[1].Source, back.Profile.Rules[1].When, back.Profile.Rules[1].Format, back.Profile.Rules[1].OutBitrate, back.Profile.Rules[1].CoverMaxPx));

        var old = JsonSerializer.Deserialize<Preset>("{\"Name\":\"Old\",\"Profile\":{\"MaxBitDepth\":16,\"MaxSampleRate\":44100}}", SyncStore.Json)!;
        Assert.Empty(old.Profile.Rules);
        Assert.Equal(3, old.Profile.EffectiveRules().Count);
    }

    [Fact]
    public void Summary_says_what_gets_converted()
    => TestCulture.Invariant(() =>
    {
        Assert.Equal("Converts to FLAC 16-bit / 44.1 kHz", new ConversionProfile { MaxBitDepth = 16, MaxSampleRate = 44100 }.Summary());
        Assert.Equal("Converts to AAC 192 kbps", P(To(RuleSource.AnyLossless, OutputFormat.Aac, outKbps: 192)).Summary());
        Assert.Equal("Everything copied as it is", P(Copy(RuleSource.AnyLossless)).Summary());
        Assert.Equal("FLAC or ALAC up to 16-bit / 44.1 kHz → copy as it is", Copy(RuleSource.FlacOrAlac, RuleWhen.UpTo).Describe());
    });
}

public class RuleFormatSetTests
{
    private static Track T(AudioCodec codec, int bits, int rate, int kbps = 0) =>
        new() { Path = "/m/a." + codec.ToString().ToLowerInvariant(), Codec = codec, BitDepth = bits, SampleRate = rate, Bitrate = kbps };

    private static ConversionRule Rule(RuleWhen when, params AudioCodec[] formats)
    {
        var r = new ConversionRule { When = when, MaxBitDepth = 16, MaxSampleRate = 44100, MaxBitrate = 256, Action = RuleAction.Copy };
        r.SetFormats(formats);
        return r;
    }

    [Fact]
    public void A_rule_applies_to_the_formats_that_are_switched_on()
    {
        var r = Rule(RuleWhen.Any, AudioCodec.Flac, AudioCodec.Wav);
        Assert.True(r.Matches(T(AudioCodec.Flac, 16, 44100)));
        Assert.True(r.Matches(T(AudioCodec.Wav, 24, 96000)));
        Assert.False(r.Matches(T(AudioCodec.Alac, 16, 44100)));
        Assert.False(r.Matches(T(AudioCodec.Mp3, 0, 44100, 320)));
        Assert.False(Rule(RuleWhen.Any).Matches(T(AudioCodec.Flac, 16, 44100))); // nothing switched on: applies to nothing
    }

    [Fact]
    public void Limits_follow_the_kind_of_song()
    {
        Assert.True(Rule(RuleWhen.UpTo, AudioCodec.Flac).Matches(T(AudioCodec.Flac, 16, 44100)));
        Assert.False(Rule(RuleWhen.UpTo, AudioCodec.Flac).Matches(T(AudioCodec.Flac, 24, 44100)));
        Assert.True(Rule(RuleWhen.Above, AudioCodec.Mp3, AudioCodec.Aac).Matches(T(AudioCodec.Mp3, 0, 44100, 320)));
        Assert.False(Rule(RuleWhen.Above, AudioCodec.Mp3, AudioCodec.Aac).Matches(T(AudioCodec.Aac, 0, 44100, 192)));
    }

    [Fact]
    public void Formats_read_as_words()
    {
        Assert.Equal("FLAC", ConversionRule.FormatsText([AudioCodec.Flac]));
        Assert.Equal("FLAC or ALAC", ConversionRule.FormatsText([AudioCodec.Alac, AudioCodec.Flac]));
        Assert.Equal("FLAC, ALAC or WAV", ConversionRule.FormatsText([AudioCodec.Wav, AudioCodec.Flac, AudioCodec.Alac]));
        Assert.Equal("Any lossless", ConversionRule.FormatsText(ConversionRule.LosslessFormats));
        Assert.Equal("Any lossy", ConversionRule.FormatsText(ConversionRule.LossyFormats));
        Assert.Equal("MP3, Ogg or Opus", ConversionRule.FormatsText([AudioCodec.Mp3, AudioCodec.Vorbis, AudioCodec.Opus]));
        Assert.Equal("no format", ConversionRule.FormatsText([]));
    }

    [Fact]
    public void Rules_saved_by_the_first_version_still_work_and_are_rewritten_as_formats_when_edited()
    {
        var json = "{\"Source\":\"FlacOrAlac\",\"When\":\"UpTo\",\"Action\":\"Copy\"}";
        var r = System.Text.Json.JsonSerializer.Deserialize<ConversionRule>(json, SyncStore.Json)!;
        Assert.Equal([AudioCodec.Flac, AudioCodec.Alac], r.FormatList());
        Assert.Equal("FLAC or ALAC", r.FormatsText());
        r.SetFormats([AudioCodec.Wav]);
        Assert.Null(r.Source);
        Assert.Equal([AudioCodec.Wav], r.FormatList());
        Assert.DoesNotContain("Source", System.Text.Json.JsonSerializer.Serialize(r, SyncStore.Json));
    }

    [Fact]
    public void Formats_survive_saving()
    {
        var r = Rule(RuleWhen.UpTo, AudioCodec.Flac, AudioCodec.Alac);
        var back = System.Text.Json.JsonSerializer.Deserialize<ConversionRule>(System.Text.Json.JsonSerializer.Serialize(r, SyncStore.Json), SyncStore.Json)!;
        Assert.Equal([AudioCodec.Flac, AudioCodec.Alac], back.FormatList());
    }
}
