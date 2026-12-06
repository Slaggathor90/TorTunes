using System.Text;
using TorTunes.Core.Models;

namespace TorTunes.Core.Library;

public sealed record M3uEntry(string Path, int DurationSeconds = -1, string? Title = null);

/// <summary>Reads and writes extended M3U playlists (UTF-8 .m3u8, also plain .m3u).</summary>
public static class M3u8
{
    /// <summary>Parses a playlist. Relative paths are resolved against <paramref name="baseDir"/> when given.</summary>
    public static List<M3uEntry> Parse(string text, string? baseDir = null)
    {
        var list = new List<M3uEntry>();
        int pendingDuration = -1;
        string? pendingTitle = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line[8..];
                var comma = rest.IndexOf(',');
                var dur = comma >= 0 ? rest[..comma] : rest;
                pendingDuration = int.TryParse(dur.Split(' ')[0], out var d) ? d : -1;
                pendingTitle = comma >= 0 ? rest[(comma + 1)..].Trim() : null;
                continue;
            }
            if (line.StartsWith('#')) continue;

            var path = line;
            if (path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                {
                path = Uri.UnescapeDataString(path[7..]); // file:///C:/x -> /C:/x, file:///Users/x -> /Users/x
                if (path.Length > 2 && path[0] == '/' && path[2] == ':') path = path[1..]; // a drive letter has no leading slash
            }
            path = path.Replace('/', System.IO.Path.DirectorySeparatorChar);
            if (baseDir != null && !System.IO.Path.IsPathRooted(path))
                path = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, path));
            list.Add(new M3uEntry(path, pendingDuration, pendingTitle));
            pendingDuration = -1;
            pendingTitle = null;
        }
        return list;
    }

    public static List<M3uEntry> Load(string file)
    {
        var bytes = File.ReadAllBytes(file);
        // .m3u8 is UTF-8; old .m3u files are often in the system code page. Use UTF-8 unless it's clearly not.
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        return Parse(text, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)));
    }

    /// <summary>
    /// Writes an extended M3U. Paths become relative to <paramref name="relativeTo"/> (a folder) when given and possible,
    /// using '/' separators so players on Android and elsewhere understand them.
    /// </summary>
    public static string Write(IEnumerable<(string Path, Track? Track)> items, string? relativeTo = null)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n");
        foreach (var (path, t) in items)
        {
            if (t != null)
            {
                var secs = (int)Math.Round(t.DurationMs / 1000.0);
                var artist = t.Artist.Length > 0 ? t.Artist : t.GroupArtist;
                sb.Append($"#EXTINF:{secs},{(artist.Length > 0 ? artist + " - " : "")}{t.DisplayTitle}\n");
            }
            var p = path;
            if (relativeTo != null && System.IO.Path.IsPathRooted(path) &&
                string.Equals(System.IO.Path.GetPathRoot(path), System.IO.Path.GetPathRoot(relativeTo), StringComparison.OrdinalIgnoreCase))
                p = System.IO.Path.GetRelativePath(relativeTo, path);
            sb.Append(p.Replace('\\', '/')).Append('\n');
        }
        return sb.ToString();
    }

    public static void Save(string file, IEnumerable<(string Path, Track? Track)> items, bool relative = true)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        File.WriteAllText(file, Write(items, relative ? dir : null), new UTF8Encoding(false));
    }
}
