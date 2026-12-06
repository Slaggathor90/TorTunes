using System.Diagnostics;
using System.Xml.Linq;

namespace TorTunes.Core.Library;

/// <summary>
/// Mac: a disk is identified by its volume UUID (what <c>diskutil info</c> reports). It stays the same when the disk is
/// unplugged and plugged in again, whatever it is mounted as under <c>/Volumes</c>.
/// </summary>
public sealed class MacVolumeLocator : IVolumeLocator
{
    private const string Prefix = "mac-uuid:";

    private readonly Func<IReadOnlyList<string>> _mountPoints;
    private readonly Func<string, string?> _uuidOf;

    public MacVolumeLocator() : this(MountPoints, DiskutilUuid) { }

    /// <summary>For tests: supply the mounted folders and their UUIDs.</summary>
    public MacVolumeLocator(Func<IReadOnlyList<string>> mountPoints, Func<string, string?> uuidOf)
    {
        _mountPoints = mountPoints;
        _uuidOf = uuidOf;
    }

    public string? IdOf(string path)
    {
        var mount = MountFor(PathUtil.Normalize(path), _mountPoints());
        return mount != null && _uuidOf(mount) is { Length: > 0 } uuid ? Prefix + uuid : null;
    }

    // ponytail: asks diskutil once per disk under /Volumes (about 0.1 s each); cache by mount point if a Mac with many disks feels slow.
    public string? RootOf(string volumeId) =>
        volumeId.StartsWith(Prefix, StringComparison.Ordinal)
            ? _mountPoints().FirstOrDefault(m => _uuidOf(m) is { } uuid && Prefix + uuid == volumeId)
            : null;

    /// <summary>The mounted folder that holds <paramref name="path"/>: the deepest one that is a parent of it.</summary>
    public static string? MountFor(string path, IEnumerable<string> mountPoints) =>
        mountPoints.Where(m => PathUtil.IsSameOrInside(path, m)).OrderByDescending(m => m.Length).FirstOrDefault();

    /// <summary>The <c>VolumeUUID</c> in the plist <c>diskutil info -plist</c> prints, or null if it has none.</summary>
    public static string? ParseVolumeUuid(string plist)
    {
        try
        {
            var key = XDocument.Parse(plist).Descendants("key").FirstOrDefault(k => k.Value == "VolumeUUID");
            return key?.NextNode is XElement { Name.LocalName: "string" } value && value.Value.Length > 0 ? value.Value : null;
        }
        catch (System.Xml.XmlException) { return null; }
    }

    /// <summary>The startup disk and what's under /Volumes (the disks a person plugs in). System volumes and disk images of Xcode are left out: each costs a diskutil call.</summary>
    private static IReadOnlyList<string> MountPoints()
    {
        try { return ["/", .. Directory.GetDirectories("/Volumes")]; }
        catch (IOException) { return ["/"]; }
        catch (UnauthorizedAccessException) { return ["/"]; }
    }

    private static string? DiskutilUuid(string mountPoint)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/sbin/diskutil", ["info", "-plist", mountPoint])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            // A disk that has stopped answering (a dead network share) must not freeze the app.
            if (!p.WaitForExit(TimeSpan.FromSeconds(5))) { p.Kill(true); return null; }
            return p.ExitCode == 0 ? ParseVolumeUuid(output.Result) : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
