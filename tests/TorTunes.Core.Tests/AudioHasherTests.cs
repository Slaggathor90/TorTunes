using TorTunes.Core.Audio;

namespace TorTunes.Core.Tests;

public class AudioHasherTests
{
    public static TheoryData<string, string> Formats => new()
    {
        { "flac", ".flac" }, { "mp3", ".mp3" }, { "m4a", ".m4a" }, { "alac", ".m4a" },
        { "wav", ".wav" }, { "aiff", ".aiff" }, { "ogg", ".ogg" }, { "opus", ".opus" },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Tag_edits_do_not_change_audio_hash(string kind, string ext)
    {
        using var dir = new TempDir();
        var f = TestAudio.Make(dir.Sub("a" + ext), kind, title: "Before");
        var before = AudioHasher.Compute(f);

        var cover = TestAudio.MakePng(dir.Path, 300);
        TestAudio.SetTags(f, t =>
        {
            t.Title = "After, with a much longer title to force tag blocks to grow and move";
            t.Performers = ["Someone"];
            t.Album = "New Album";
            t.Comment = new string('x', 5000);
        }, cover);

        var after = AudioHasher.Compute(f);
        Assert.Equal(before, after);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Different_audio_gives_different_hash(string kind, string ext)
    {
        using var dir = new TempDir();
        var a = TestAudio.Make(dir.Sub("a" + ext), kind, freq: 440);
        var b = TestAudio.Make(dir.Sub("b" + ext), kind, freq: 660);
        Assert.NotEqual(AudioHasher.Compute(a), AudioHasher.Compute(b));
    }

    [Fact]
    public void Flac_uses_streaminfo_md5()
    {
        using var dir = new TempDir();
        var f = TestAudio.Make(dir.Sub("a.flac"), "flac");
        Assert.StartsWith("flacmd5:", AudioHasher.Compute(f));
    }
}
