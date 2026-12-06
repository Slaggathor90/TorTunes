using System.Diagnostics;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;

namespace TorTunes.Playback.Tests;

// BASS is process-global; keep engine tests from running in parallel.
[CollectionDefinition("bass", DisableParallelization = true)]
public class BassCollection;

[Collection("bass")]
public class GaplessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-tests", Guid.NewGuid().ToString("N"));

    public GaplessTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>A file holding a constant level for exactly <paramref name="samples"/> samples.</summary>
    private string MakeDc(string name, double level, int samples, int rate = 44100, string codec = "flac")
    {
        var path = Path.Combine(_dir, name);
        var c = codec == "flac" ? "-c:a flac -sample_fmt s16" : "-c:a pcm_s16le";
        var psi = new ProcessStartInfo(FfmpegLocator.Require(),
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"-hide_banner -loglevel error -y -f lavfi -i \"aevalsrc={level}|{level}:s={rate}:d={samples / (double)rate}\" -t {samples / (double)rate} {c} \"{path}\""))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
        return path;
    }

    private static Track T(long id, string path) => new() { Id = id, Path = path, Title = Path.GetFileName(path) };

    /// <summary>Plays the queue through the decode-only mixer and returns the left-channel samples.</summary>
    private static List<float> Render(PlaybackController ctl, int maxFrames)
    {
        var samples = new List<float>();
        var buf = new float[4096];
        int silentReads = 0;
        while (samples.Count < maxFrames && silentReads < 20)
        {
            int n = ctl.Engine.ReadDecoded(buf);
            bool allZero = true;
            for (int i = 0; i < n; i += 2)
            {
                samples.Add(buf[i]);
                if (buf[i] != 0) allZero = false;
            }
            silentReads = allZero ? silentReads + 1 : 0;
            Thread.Sleep(1); // let the thread-pool "prepare next" work run, as it would in real time
        }
        return samples;
    }

    [Fact]
    public void Consecutive_tracks_play_with_no_gap_and_no_overlap()
    {
        const int n = 44100;
        var a = MakeDc("a.flac", 0.5, n);
        var b = MakeDc("b.flac", 0.25, n);
        var c = MakeDc("c.wav", 0.125, n, codec: "wav");

        using var ctl = new PlaybackController(OutputMode.Decode);
        Assert.Equal(44100, ctl.Engine.OutputRate);
        ctl.PlayTracks([T(1, a), T(2, b), T(3, c)]);
        var s = Render(ctl, n * 4);

        int firstNonZero = s.FindIndex(x => x != 0);
        Assert.Equal(0, firstNonZero);

        // Exactly n samples of each level, back to back, then silence.
        AssertRun(s, 0, n, 0.5f);
        AssertRun(s, n, n, 0.25f);
        AssertRun(s, 2 * n, n, 0.125f);
        Assert.All(s.Skip(3 * n), x => Assert.Equal(0f, x));

        Assert.Equal(3, ctl.Queue.Current!.Id);
    }

    [Fact]
    public void Queue_changes_after_start_are_respected()
    {
        const int n = 22050;
        var a = MakeDc("a.flac", 0.5, n);
        var b = MakeDc("b.flac", 0.25, n);
        var x = MakeDc("x.flac", 0.75, n);

        using var ctl = new PlaybackController(OutputMode.Decode);
        ctl.PlayTracks([T(1, a), T(2, b)]);
        ctl.Queue.PlayNext([T(9, x)]); // should now play a, x, b
        var s = Render(ctl, n * 4);

        AssertRun(s, 0, n, 0.5f);
        AssertRun(s, n, n, 0.75f);
        AssertRun(s, 2 * n, n, 0.25f);
    }

    [Fact]
    public void Repeat_one_replays_the_same_track_gaplessly()
    {
        const int n = 11025;
        var a = MakeDc("a.flac", 0.5, n);
        var b = MakeDc("b.flac", 0.25, n);

        using var ctl = new PlaybackController(OutputMode.Decode);
        ctl.Repeat = RepeatMode.One;
        ctl.PlayTracks([T(1, a), T(2, b)]);
        var s = Render(ctl, n * 3);
        AssertRun(s, 0, n * 3, 0.5f);
    }

    private static void AssertRun(List<float> s, int start, int count, float level)
    {
        Assert.True(s.Count >= start + count, $"Only {s.Count} samples rendered, expected at least {start + count}.");
        for (int i = start; i < start + count; i++)
            if (Math.Abs(s[i] - level) > 0.001f)
                Assert.Fail($"Sample {i} is {s[i]}, expected {level} (run {start}..{start + count}).");
    }
}
