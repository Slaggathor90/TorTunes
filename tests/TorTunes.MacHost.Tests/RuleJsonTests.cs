using System.Text.Json;
using TorTunes.Sync.Models;

namespace TorTunes.MacHost.Tests;

/// <summary>The Mac screen reads and writes rules as JSON with these exact names and words (RuleDto in Devices.swift).</summary>
public class RuleJsonTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Rules_use_the_names_and_words_the_Mac_screen_expects()
    {
        var json = JsonSerializer.Serialize(new ConversionProfile().EffectiveRules(), Web);
        foreach (var expected in new[] { "\"formats\":[\"Flac\",\"Alac\"]", "\"when\":\"UpTo\"", "\"action\":\"Copy\"", "\"action\":\"Convert\"", "\"format\":\"Flac\"",
                                         "\"maxBitDepth\":", "\"maxSampleRate\":", "\"maxBitrate\":", "\"outBitDepth\":", "\"outSampleRate\":", "\"outBitrate\":", "\"coverMaxPx\":-1" })
            Assert.Contains(expected, json);
    }

    [Fact]
    public void Rules_sent_back_from_the_Mac_screen_are_understood()
    {
        const string sent = "[{\"formats\":[\"Mp3\",\"Opus\"],\"when\":\"Above\",\"maxBitDepth\":16,\"maxSampleRate\":44100,\"maxBitrate\":256,\"action\":\"Convert\",\"format\":\"Aac\"," +
                            "\"outBitDepth\":16,\"outSampleRate\":44100,\"outBitrate\":192,\"coverMaxPx\":500}]";
        var rule = JsonSerializer.Deserialize<List<ConversionRule>>(sent, Web)!.Single();
        Assert.Equal(["Mp3", "Opus"], rule.Formats);
        Assert.True(rule.SourceIsLossy);
        Assert.Equal((RuleWhen.Above, RuleAction.Convert, OutputFormat.Aac, 192, 500),
            (rule.When, rule.Action, rule.Format, rule.OutBitrate, rule.CoverMaxPx));
    }
}
