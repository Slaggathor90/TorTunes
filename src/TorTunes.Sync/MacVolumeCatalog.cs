using System.Diagnostics;
using System.Xml.Linq;
using TorTunes.Core;

namespace TorTunes.Sync;

/// <summary>What <c>diskutil info</c> tells about one mounted disk.</summary>
public sealed record MacDiskInfo(string Uuid, string Label, bool Removable, string Format);

/// <summary>
/// Mac: the disks under /Volumes (plus the startup disk), identified by volume UUID ("mac-uuid:..."), the same ids as
/// <see cref="Core.Library.MacVolumeLocator"/>. Set <see cref="VolumeInfo.Catalog"/> to one at startup.
/// </summary>
public sealed class MacVolumeCatalog : IVolumeCatalog
{
    private const string Prefix = "mac-uuid:";
    private readonly Func<IReadOnlyList<string>> _mounts;
    private readonly Func<string, MacDiskInfo?> _info;
    private readonly Func<string, (long Total, long Free)> _space;

    public MacVolumeCatalog() : this(Mounts, Diskutil, Space) { }

    /// <summary>For tests: pretend disks.</summary>
    public MacVolumeCatalog(Func<IReadOnlyList<string>> mounts, Func<string, MacDiskInfo?> info, Func<string, (long, long)> space)
    {
        _mounts = mounts; _info = info; _space = space;
    }

    public IReadOnlyList<VolumeEntry> List()
    {
        var list = new List<VolumeEntry>();
        foreach (var m in _mounts())
        {
            if (_info(m) is not { } d) continue;
            var (total, free) = _space(m);
            list.Add(new VolumeEntry(m, d.Label, Prefix + d.Uuid, d.Removable, total, free, d.Format));
        }
        return list.OrderBy(v => v.Removable ? 0 : 1).ThenBy(v => v.RootPath, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The mounted disk holding <paramref name="path"/>. A folder under /Volumes belongs to the disk mounted there or to none:
    /// an unplugged card's folder is not on the startup disk, even though "/" is a parent of it.
    /// </summary>
    public string? RootOf(string path)
    {
        var full = PathUtil.Normalize(path);
        var mounts = _mounts();
        var deepest = mounts.Where(m => m != "/" && PathUtil.IsSameOrInside(full, m)).OrderByDescending(m => m.Length).FirstOrDefault();
        if (deepest != null) return deepest;
        if (PathUtil.IsSameOrInside(full, "/Volumes")) return null;
        return mounts.Contains("/") ? "/" : null;
    }

    // ponytail: one diskutil call per disk each time the list is asked for (about 0.1 s each); cache by mount point if it feels slow.
    private static IReadOnlyList<string> Mounts()
    {
        try { return ["/", .. Directory.GetDirectories("/Volumes").Where(d => !IsLinkToRoot(d))]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ["/"]; }
    }

    private static bool IsLinkToRoot(string dir) => new DirectoryInfo(dir).LinkTarget is { } t && (t == "/" || Path.GetFullPath(t, "/Volumes") == "/");

    private static (long, long) Space(string mount)
    {
        try { var d = new DriveInfo(mount); return (d.TotalSize, d.AvailableFreeSpace); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return (0, 0); }
    }

    /// <summary>Reads the plist <c>diskutil info -plist</c> prints: UUID, name, whether the media is removable, the file system.</summary>
    public static MacDiskInfo? ParseInfo(string plist)
    {
        try
        {
            var dict = XDocument.Parse(plist).Descendants("dict").FirstOrDefault();
            if (dict == null) return null;
            var values = new Dictionary<string, string>();
            var nodes = dict.Elements().ToList();
            for (var i = 0; i + 1 < nodes.Count; i += 2)
                if (nodes[i].Name.LocalName == "key") values[nodes[i].Value] = nodes[i + 1].Name.LocalName is "true" or "false" ? nodes[i + 1].Name.LocalName : nodes[i + 1].Value;
            if (!values.TryGetValue("VolumeUUID", out var uuid) || uuid.Length == 0) return null;
            bool Yes(string k) => values.TryGetValue(k, out var v) && v == "true";
            // An SD card in a reader or a USB stick: removable or ejectable media that isn't the machine's own disk.
            var removable = (Yes("RemovableMediaOrExternalDevice") || Yes("Removable") || Yes("Ejectable")) && !Yes("Internal");
            return new MacDiskInfo(uuid, values.GetValueOrDefault("VolumeName", ""), removable, values.GetValueOrDefault("FilesystemName", ""));
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static MacDiskInfo? Diskutil(string mount)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/sbin/diskutil", ["info", "-plist", mount])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromSeconds(5))) { p.Kill(true); return null; }
            return p.ExitCode == 0 ? ParseInfo(output.Result) : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
