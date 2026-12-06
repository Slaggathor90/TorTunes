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
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already finished (a Mac says "No such process")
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

    /// <summary>Bar height when there's no waveform: a low flat wave, so seeking still works.</summary>
    public const float FlatLevel = 0.3f;

    /// <summary>
    /// The peaks as 0–1 bar heights for drawing, the same way the JM21 player does. Loud, heavily compressed
    /// recordings have peaks that are nearly all at the top, which would draw as a flat block; stretching the range
    /// from the quieter parts (the 15th percentile) up to the loudest peak brings back their shape. Anything quieter
    /// than that (fade-ins, silences) shrinks towards the bottom. No peaks gives a low flat wave.
    /// </summary>
    public static float[] Levels(ReadOnlySpan<byte> peaks, int bars)
    {
        var levels = new float[bars];
        if (peaks.Length == 0) { Array.Fill(levels, FlatLevel); return levels; }
        var raw = new float[bars];
        for (int i = 0; i < bars; i++)
        {
            int from = i * peaks.Length / bars;
            int to = Math.Min(peaks.Length, Math.Max(from + 1, (i + 1) * peaks.Length / bars));
            int m = 0;
            for (int j = from; j < to; j++) m = Math.Max(m, peaks[j]);
            raw[i] = m / 255f;
        }
        var sorted = raw.Order().ToArray();
        var lo = sorted[sorted.Length * 15 / 100];
        var hi = sorted[^1];
        if (hi - lo < 0.02f) return raw; // nothing to stretch (silence, or a perfectly flat file)
        const float floor = 0.1f;
        for (int i = 0; i < bars; i++)
        {
            var v = raw[i];
            levels[i] = v >= lo ? floor + (1f - floor) * ((v - lo) / (hi - lo)) : floor * (lo > 0f ? v / lo : 0f);
        }
        return levels;
    }
}
