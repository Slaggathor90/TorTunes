using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;
using TorTunes.Shared;
using TorTunes.Sync;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>
/// The seek bar's waveform. Same source as Windows: the one sync works out for the JM21 player, cached in the database by audio
/// hash; a song never synced gets it worked out with ffmpeg (one at a time) and cached. No ffmpeg or a file that can't be decoded
/// gives the low flat wave, so seeking still works.
/// </summary>
public static class WaveformMethods
{
    private static readonly Dictionary<string, byte[]> Memory = [];
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public static void Register(Bridge bridge, LibraryService library)
    {
        var repo = new WaveformRepository(library.Db);
        bridge.Add("library.waveform", async args =>
        {
            var id = args.GetProperty("id").GetInt64();
            var t = library.AllTracks.FirstOrDefault(x => x.Id == id);
            var peaks = t == null ? [] : await PeaksAsync(repo, t);
            return new { levels = Waveform.Levels(peaks, Waveform.Slices) };
        });
    }

    private static async Task<byte[]> PeaksAsync(WaveformRepository repo, Track t)
    {
        var key = string.IsNullOrEmpty(t.AudioHash) ? "path:" + t.Path : t.AudioHash;
        lock (Memory) if (Memory.TryGetValue(key, out var known)) return known;
        byte[]? peaks = null;
        try { if (!string.IsNullOrEmpty(t.AudioHash)) peaks = await Task.Run(() => repo.Get(t.AudioHash)); } catch (Exception) { }
        if (peaks == null)
        {
            if (FfmpegLocator.Find() is not { } ffmpeg) return []; // not remembered: ffmpeg may be installed later
            await OneAtATime.WaitAsync();
            try { peaks = await Task.Run(() => Waveform.ComputeAsync(ffmpeg, t.Path, CancellationToken.None)); }
            catch (Exception) { peaks = []; } // can't be decoded: "tried and failed", like sync
            finally { OneAtATime.Release(); }
            if (!string.IsNullOrEmpty(t.AudioHash)) { try { var p = peaks; await Task.Run(() => repo.Set(t.AudioHash, p)); } catch (Exception) { } }
        }
        lock (Memory) Memory[key] = peaks;
        return peaks;
    }
}
