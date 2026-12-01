using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Tests;

namespace TorTunes.Sync.Tests;

/// <summary>120-value waveforms for the JM21 player (JM21-PLAN step 4).</summary>
public class WaveformTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Peaks_are_120_slices_scaled_so_the_loudest_is_255()
    {
        // 1200 samples: slice i (10 samples each) peaks at i * 100.
        var samples = new short[1200];
        for (int i = 0; i < 120; i++) samples[i * 10 + 3] = (short)(-(i * 100)); // negative peaks count too
        var w = Waveform.FromSamples(samples);
        Assert.Equal(120, w.Length);
        Assert.Equal(255, w[119]);
        Assert.Equal(0, w[0]);
        Assert.Equal((byte)Math.Round(60 * 100 * 255.0 / (119 * 100)), w[60]);
    }

    [Fact]
    public void Silence_gives_all_zeros_and_very_short_audio_still_gives_120_values()
    {
        Assert.All(Waveform.FromSamples(new short[5000]), b => Assert.Equal(0, b));
        var tiny = Waveform.FromSamples([1000, -2000, 500]);
        Assert.Equal(120, tiny.Length);
        Assert.Equal(255, tiny.Max());
        Assert.Empty(Waveform.FromSamples([]));
    }

    [Fact]
    public async Task A_real_file_gives_a_full_waveform()
    {
        var f = TestAudio.Make(_dir.Sub("tone.flac"), "flac", seconds: 2);
        var w = await Waveform.ComputeAsync(FfmpegLocator.Require(), f, CancellationToken.None);
        Assert.Equal(120, w.Length);
        Assert.Equal(255, w.Max());
        Assert.True(w.Min() > 100, "a steady tone is loud in every slice");
    }

    [Fact]
    public async Task An_unreadable_file_throws_so_the_caller_can_log_it()
    {
        var f = _dir.Sub("broken.flac");
        File.WriteAllText(f, "not audio");
        await Assert.ThrowsAnyAsync<Exception>(() => Waveform.ComputeAsync(FfmpegLocator.Require(), f, CancellationToken.None));
    }

    [Fact]
    public void Repository_stores_by_audio_hash_including_empty_ones()
    {
        var repo = new WaveformRepository(new LibraryDb(_dir.Sub("db", "library.db")));
        Assert.Null(repo.Get("abc"));
        repo.Set("abc", [1, 2, 3]);
        repo.Set("bad", []);
        Assert.Equal([1, 2, 3], repo.Get("abc"));
        Assert.Empty(repo.Get("bad")!);
        Assert.Equal(["abc", "bad"], repo.Known(["abc", "bad", "missing"]).Order());
    }
}
