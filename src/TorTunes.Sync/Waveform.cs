using System.Diagnostics;

namespace TorTunes.Sync;

/// <summary>
/// The waveform the JM21 player draws (SYNC-FORMAT.md): 120 peak levels (0–255) from the master's decoded audio,
/// one per equal time slice, scaled so the loudest slice is 255.
/// </summary>
public static class Waveform
{
    public const int Slices = 120;

    /// <summary>Mono decode rate: plenty for 120 peaks, and quick.</summary>
    private const int SampleRate = 2000;

    /// <summary>Peaks of mono 16-bit samples. Empty input gives an empty array.</summary>
    public static byte[] FromSamples(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return [];
        var peaks = new int[Slices];
        for (int s = 0; s < Slices; s++)
        {
            // Equal slices of time; with fewer samples than slices, neighbours share a sample.
            int from = (int)((long)s * samples.Length / Slices);
            int to = Math.Max(from + 1, (int)((long)(s + 1) * samples.Length / Slices));
            int peak = 0;
            for (int i = from; i < to && i < samples.Length; i++)
                peak = Math.Max(peak, Math.Abs((int)samples[i]));
            peaks[s] = peak;
        }
        int max = peaks.Max();
        var result = new byte[Slices];
        if (max == 0) return result;
        for (int s = 0; s < Slices; s++) result[s] = (byte)Math.Round(peaks[s] * 255.0 / max);
        return result;
    }

    /// <summary>Decodes the file with ffmpeg to mono PCM at a low rate and works out its peaks. Throws if it can't.</summary>
    public static async Task<byte[]> ComputeAsync(string ffmpegPath, string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpegPath,
            $"-hide_banner -nostdin -loglevel error -i \"{path}\" -map 0:a:0 -vn -ac 1 -ar {SampleRate} -f s16le -acodec pcm_s16le pipe:1")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var pcm = new MemoryStream();
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(pcm, ct);
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed: {(await stderr).Trim()}");
        var bytes = pcm.GetBuffer().AsSpan(0, (int)pcm.Length & ~1);
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes);
        if (samples.Length == 0) throw new InvalidOperationException("No audio could be decoded.");
        return FromSamples(samples);
    }
}
