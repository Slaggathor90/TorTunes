namespace TorTunes.Sync.Tests;

public class SyncEtaTests
{
    private const long MB = 1024 * 1024;

    [Fact]
    public void Time_left_is_data_left_divided_by_average_speed()
    {
        // 100 MB planned, 25 MB written in 10 s (2.5 MB/s), sizes as estimated: 75 MB left → 30 s.
        var left = SyncEta.Compute(100 * MB, 25 * MB, 25 * MB, TimeSpan.FromSeconds(10));
        Assert.Equal(30, left!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void Data_left_is_corrected_by_how_real_sizes_compared_with_the_estimates()
    {
        // Converted files came out half the estimated size: 75 MB of estimates left is really ~37.5 MB.
        // Written 12.5 MB in 10 s = 1.25 MB/s → 30 s.
        var left = SyncEta.Compute(100 * MB, 25 * MB, 25 * MB / 2, TimeSpan.FromSeconds(10));
        Assert.Equal(30, left!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void No_guess_until_warmed_up_and_something_is_written()
    {
        Assert.Null(SyncEta.Compute(100 * MB, 0, 0, TimeSpan.FromSeconds(30)));
        Assert.Null(SyncEta.Compute(100 * MB, 5 * MB, 5 * MB, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Failed_files_leave_the_work_left()
    {
        var eta = new SyncEta(100 * MB);
        eta.FileDone(50 * MB, 50 * MB);
        eta.FileSkipped(50 * MB);
        Assert.Equal(TimeSpan.Zero, eta.RemainingAfter(TimeSpan.FromSeconds(10))); // everything that will be written is written
    }

    [Theory]
    [InlineData(20, "Less than a minute left")]
    [InlineData(61, "About 2 min left")]
    [InlineData(12 * 60, "About 12 min left")]
    [InlineData(60 * 60, "About 1 h left")]
    [InlineData(65 * 60, "About 1 h 5 min left")]
    public void Described_in_plain_words(int seconds, string text) =>
        Assert.Equal(text, SyncEta.Describe(TimeSpan.FromSeconds(seconds)));
}
