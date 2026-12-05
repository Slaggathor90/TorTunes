using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;
using TorTunes.Sync;

namespace TorTunes.App.Services;

/// <summary>
/// Waveforms for the seek bars. It's the same one sync works out for the JM21 player, cached in the database by audio
/// hash, so tag edits don't redo it. A song that was never synced gets it worked out with ffmpeg, in the background,
/// and cached for next time. One ffmpeg at a time; the player bar and the big cover view share the result.
/// Used from the UI thread only.
/// </summary>
public static class WaveformLoader
{
    private static readonly Dictionary<string, byte[]> Memory = [];          // by audio hash (or path)
    private static readonly Dictionary<string, Task<byte[]?>> Loading = [];  // in flight, by the same key
    private static readonly Dictionary<string, int> Waiting = [];            // how many seek bars still want it
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>
    /// The song's peaks (empty when it can't be decoded), or null when they can't be had (no ffmpeg, or nobody
    /// wanted them any more by the time it was their turn). Cancelling only stops waiting (e.g. the song changed).
    /// </summary>
    public static async Task<byte[]?> LoadAsync(Track t, CancellationToken ct)
    {
        var key = string.IsNullOrEmpty(t.AudioHash) ? "path:" + t.Path : t.AudioHash;
        if (Memory.TryGetValue(key, out var known)) return known;
        if (!Loading.TryGetValue(key, out var task))
        {
            task = LoadCore(t, key);
            Loading[key] = task;
        }
        Waiting[key] = Waiting.GetValueOrDefault(key) + 1;
        try { return await task.WaitAsync(ct); }
        finally { Waiting[key]--; }
    }

    private static async Task<byte[]?> LoadCore(Track t, string key)
    {
        try
        {
            var hash = t.AudioHash;
            var repo = new WaveformRepository(App.Library.Db);
            byte[]? peaks = null;
            try { if (!string.IsNullOrEmpty(hash)) peaks = await Task.Run(() => repo.Get(hash)); }
            catch (Exception) { } // the cache can't be read: work it out instead
            if (peaks == null)
            {
                if (FfmpegLocator.Find() is not { } ffmpeg) return null;
                await OneAtATime.WaitAsync();
                try
                {
                    // Skipping through songs: only the ones still on screen get worked out.
                    if (Waiting.GetValueOrDefault(key) <= 0) return null;
                    try { peaks = await Task.Run(() => Waveform.ComputeAsync(ffmpeg, t.Path, CancellationToken.None)); }
                    catch (Exception) { peaks = []; } // can't be decoded: "tried and failed", like sync
                }
                finally { OneAtATime.Release(); }
                if (!string.IsNullOrEmpty(hash))
                {
                    var p = peaks;
                    try { await Task.Run(() => repo.Set(hash, p)); } catch (Exception) { }
                }
            }
            Memory[key] = peaks;
            return peaks;
        }
        finally
        {
            Loading.Remove(key);
        }
    }
}
