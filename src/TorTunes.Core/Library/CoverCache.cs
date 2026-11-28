using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Text;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;

namespace TorTunes.Core.Library;

/// <summary>
/// Small JPEG thumbnails of album art on disk, keyed by the art's hash, so the album grid
/// doesn't re-read big embedded images. Falls back to cover.jpg / folder.jpg next to the file.
/// </summary>
public sealed class CoverCache(string folder)
{
    private static readonly string[] FolderArtNames = ["cover.jpg", "cover.png", "folder.jpg", "folder.png", "front.jpg", "front.png", "albumart.jpg"];
    private readonly ConcurrentDictionary<string, Lazy<string?>> _inflight = new();

    public string Folder { get; } = folder;

    public static string DefaultFolder =>
        Path.Combine(Path.GetDirectoryName(Data.LibraryDb.DefaultPath)!, "covers");

    /// <summary>Path to a thumbnail at most <paramref name="size"/> px, creating it if needed. Null if the track has no art.</summary>
    public string? GetThumbnailPath(Track t, int size)
    {
        string key;
        Func<byte[]?> load;
        if (t.HasCover && !string.IsNullOrEmpty(t.CoverHash))
        {
            key = t.CoverHash;
            load = () => SafeRead(() => TagReader.ReadCover(t.Path));
        }
        else
        {
            var art = FindFolderArt(t.Path);
            if (art == null) return null;
            var fi = new FileInfo(art);
            key = "f" + Convert.ToHexStringLower(XxHash64.Hash(Encoding.UTF8.GetBytes($"{PathUtil.Key(art)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")));
            load = () => SafeRead(() => File.ReadAllBytes(art));
        }

        var file = Path.Combine(Folder, $"{key}_{size}.jpg");
        if (File.Exists(file)) return file;

        // Several views may ask for the same thumbnail at once: build it only once.
        var lazy = _inflight.GetOrAdd(file, f => new Lazy<string?>(() => Build(f, load, size)));
        try { return lazy.Value; }
        finally { _inflight.TryRemove(file, out _); }
    }

    /// <summary>Full-size art bytes for a track (embedded first, then folder image).</summary>
    public static byte[]? GetFullArt(Track t)
    {
        if (t.HasCover) { var b = SafeRead(() => TagReader.ReadCover(t.Path)); if (b != null) return b; }
        var art = FindFolderArt(t.Path);
        return art == null ? null : SafeRead(() => File.ReadAllBytes(art));
    }

    public static string? FindFolderArt(string trackPath)
    {
        var dir = Path.GetDirectoryName(trackPath);
        if (dir == null) return null;
        foreach (var name in FolderArtNames)
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private string? Build(string file, Func<byte[]?> load, int size)
    {
        if (File.Exists(file)) return file;
        var data = load();
        if (data == null || data.Length == 0) return null;
        try
        {
            var jpg = ImageTools.FitJpeg(data, size, 85, keepSmallOriginal: false);
            Directory.CreateDirectory(Folder);
            var tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllBytes(tmp, jpg);
            File.Move(tmp, file, overwrite: true);
            return file;
        }
        catch (Exception)
        {
            return null; // broken image: show the placeholder
        }
    }

    private static byte[]? SafeRead(Func<byte[]?> f)
    {
        try { return f(); } catch { return null; }
    }
}
