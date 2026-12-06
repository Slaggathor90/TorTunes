using System.Runtime.InteropServices;
using TorTunes.Core;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

/// <summary>A ready disk. <see cref="Id"/> is the same kind of id <see cref="Core.Library.IVolumeLocator"/> uses ("win-serial:...", "mac-uuid:...").</summary>
public sealed record VolumeEntry(string RootPath, string Label, string Id, bool Removable, long TotalBytes, long FreeBytes, string Format);

/// <summary>
/// What a platform has to tell the sync about its disks. Windows: <see cref="WindowsVolumeCatalog"/>. The Mac supplies its own
/// (set <see cref="VolumeInfo.Catalog"/> at startup).
/// </summary>
public interface IVolumeCatalog
{
    /// <summary>Ready disks right now, removable ones (SD card readers, USB) first.</summary>
    IReadOnlyList<VolumeEntry> List();

    /// <summary>
    /// The root of the connected disk that holds <paramref name="path"/> (the folder may not exist yet), or null if that disk
    /// isn't there. Must be the disk's own root, never a parent disk's: on a Mac an unplugged card's folder is NOT on "/".
    /// </summary>
    string? RootOf(string path);
}

/// <summary>Finds disks by id so a preset follows its SD card across drive letters (or mount names).</summary>
public static class VolumeInfo
{
    /// <summary>Set by the app at startup on a Mac. Windows has its own by default.</summary>
    public static IVolumeCatalog? Catalog { get; set; } = OperatingSystem.IsWindows() ? new WindowsVolumeCatalog() : null;

    /// <summary>Ready disks on this computer. Removable ones first.</summary>
    public static IReadOnlyList<VolumeEntry> List() => Catalog?.List() ?? [];

    /// <summary>The id a destination is looked up by: the new <see cref="Destination.VolumeId"/>, or the Windows serial older presets have.</summary>
    public static string? IdOf(Destination d) =>
        d.VolumeId.Length > 0 ? d.VolumeId : d.VolumeSerial != 0 ? WindowsVolumeCatalog.IdOf(d.VolumeSerial) : null;

    /// <summary>The current absolute folder for a destination, or null if the volume isn't connected.</summary>
    public static string? Resolve(Destination d)
    {
        switch (d.Kind)
        {
            case DestinationKind.Folder:
                if (string.IsNullOrWhiteSpace(d.FolderPath)) return null;
                if (Catalog != null) return Catalog.RootOf(d.FolderPath) != null ? PathUtil.Normalize(d.FolderPath) : null;
                var root = Path.GetPathRoot(Path.GetFullPath(d.FolderPath));
                return root != null && Directory.Exists(root) ? PathUtil.Normalize(d.FolderPath) : null;
            case DestinationKind.Volume:
                if (IdOf(d) is not { } id) return null;
                var vol = List().FirstOrDefault(v => v.Id == id);
                if (vol == null) return null;
                return PathUtil.Normalize(Path.Combine(vol.RootPath, d.VolumeRelativePath.TrimStart('\\', '/')));
            default:
                return null;
        }
    }

    /// <summary>Makes a Volume destination from a folder on a removable drive (keeps working if the letter or mount name changes).</summary>
    public static Destination ForFolder(string folder, bool preferVolume)
    {
        var full = PathUtil.Normalize(folder);
        if (preferVolume && Catalog?.RootOf(full) is { } root)
        {
            var vol = List().FirstOrDefault(v => v.Removable && PathUtil.Key(v.RootPath) == PathUtil.Key(root));
            if (vol != null)
            {
                var rel = PathUtil.IsSameOrInside(full, vol.RootPath) ? full[Math.Min(full.Length, vol.RootPath.Length)..] : "";
                return new Destination
                {
                    Kind = DestinationKind.Volume, VolumeId = vol.Id, VolumeSerial = WindowsVolumeCatalog.SerialOf(vol.Id) ?? 0,
                    VolumeLabel = vol.Label, VolumeRelativePath = rel,
                };
            }
        }
        return new Destination { Kind = DestinationKind.Folder, FolderPath = full };
    }
}

/// <summary>Free/total space of the volume holding a path. Replaceable in tests.</summary>
public interface IStorageInfo
{
    (long Free, long Total) Get(string path);
}

public sealed class DriveStorageInfo : IStorageInfo
{
    public (long Free, long Total) Get(string path)
    {
        // The disk's own root (on a Mac "/" would be the startup disk, not the card).
        var root = VolumeInfo.Catalog?.RootOf(path) ?? Path.GetPathRoot(Path.GetFullPath(path))!;
        var d = new DriveInfo(root);
        return (d.AvailableFreeSpace, d.TotalSize);
    }
}

/// <summary>Windows: disks by volume serial number (it changes only when the disk is formatted).</summary>
public sealed partial class WindowsVolumeCatalog : IVolumeCatalog
{
    public const string Prefix = "win-serial:";

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(string rootPathName, char[]? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags, char[]? fileSystemNameBuffer, int nFileSystemNameSize);

    public static string IdOf(uint serial) => Prefix + serial.ToString("X8");

    /// <summary>The serial inside a "win-serial:XXXXXXXX" id, or null for other kinds of id.</summary>
    public static uint? SerialOf(string id) =>
        id.StartsWith(Prefix, StringComparison.Ordinal) && uint.TryParse(id[Prefix.Length..], System.Globalization.NumberStyles.HexNumber, null, out var s) ? s : null;

    public static uint? GetSerial(string rootPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(rootPath));
        if (root == null) return null;
        return GetVolumeInformation(root, null, 0, out var serial, out _, out _, null, 0) ? serial : null;
    }

    public IReadOnlyList<VolumeEntry> List()
    {
        var list = new List<VolumeEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.NoRootDirectory) continue;
                var serial = GetSerial(d.RootDirectory.FullName);
                if (serial == null) continue;
                list.Add(new VolumeEntry(d.RootDirectory.FullName, d.VolumeLabel, IdOf(serial.Value), d.DriveType == DriveType.Removable,
                    d.TotalSize, d.AvailableFreeSpace, d.DriveFormat));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderBy(v => v.Removable ? 0 : 1).ThenBy(v => v.RootPath).ToList();
    }

    public string? RootOf(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return root != null && Directory.Exists(root) ? root : null;
    }
}

/// <summary>Windows: a disk is identified by its volume serial number (used for library folders).</summary>
public sealed class WindowsVolumeLocator : TorTunes.Core.Library.IVolumeLocator
{
    public string? IdOf(string path) => WindowsVolumeCatalog.GetSerial(path) is { } serial ? WindowsVolumeCatalog.IdOf(serial) : null;

    public string? RootOf(string volumeId) =>
        volumeId.StartsWith(WindowsVolumeCatalog.Prefix, StringComparison.Ordinal)
            ? new WindowsVolumeCatalog().List().FirstOrDefault(v => v.Id == volumeId)?.RootPath
            : null;
}
