using System.Runtime.InteropServices;
using System.Text;
using TorTunes.Core;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public sealed record VolumeEntry(string RootPath, string Label, uint Serial, DriveType Type, long TotalBytes, long FreeBytes, string Format);

/// <summary>Finds volumes by serial number so a preset follows its SD card across drive letters.</summary>
public static partial class VolumeInfo
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(string rootPathName, char[]? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags, char[]? fileSystemNameBuffer, int nFileSystemNameSize);

    public static uint? GetSerial(string rootPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(rootPath));
        if (root == null) return null;
        return GetVolumeInformation(root, null, 0, out var serial, out _, out _, null, 0) ? serial : null;
    }

    /// <summary>Ready volumes on this PC. Removable ones (SD card readers, USB) first.</summary>
    public static IReadOnlyList<VolumeEntry> List()
    {
        var list = new List<VolumeEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.NoRootDirectory) continue;
                var serial = GetSerial(d.RootDirectory.FullName);
                if (serial == null) continue;
                list.Add(new VolumeEntry(d.RootDirectory.FullName, d.VolumeLabel, serial.Value, d.DriveType, d.TotalSize, d.AvailableFreeSpace, d.DriveFormat));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderBy(v => v.Type == DriveType.Removable ? 0 : 1).ThenBy(v => v.RootPath).ToList();
    }

    /// <summary>The current absolute folder for a destination, or null if the volume isn't connected.</summary>
    public static string? Resolve(Destination d)
    {
        switch (d.Kind)
        {
            case DestinationKind.Folder:
                if (string.IsNullOrWhiteSpace(d.FolderPath)) return null;
                var root = Path.GetPathRoot(Path.GetFullPath(d.FolderPath));
                return root != null && Directory.Exists(root) ? PathUtil.Normalize(d.FolderPath) : null;
            case DestinationKind.Volume:
                var vol = List().FirstOrDefault(v => v.Serial == d.VolumeSerial);
                if (vol == null) return null;
                return PathUtil.Normalize(Path.Combine(vol.RootPath, d.VolumeRelativePath.TrimStart('\\', '/')));
            default:
                return null;
        }
    }

    /// <summary>Makes a Volume destination from a folder on a removable drive (keeps working if the letter changes).</summary>
    public static Destination ForFolder(string folder, bool preferVolume)
    {
        var full = PathUtil.Normalize(folder);
        var root = Path.GetPathRoot(full)!;
        if (preferVolume)
        {
            var drive = new DriveInfo(root);
            var serial = GetSerial(root);
            if (serial != null && drive.DriveType == DriveType.Removable)
            {
                return new Destination
                {
                    Kind = DestinationKind.Volume, VolumeSerial = serial.Value, VolumeLabel = drive.VolumeLabel,
                    VolumeRelativePath = full.Length > root.Length ? full[root.Length..] : "",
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
        var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        return (d.AvailableFreeSpace, d.TotalSize);
    }
}

/// <summary>Windows: a disk is identified by its volume serial number (it changes only when the disk is formatted).</summary>
public sealed class WindowsVolumeLocator : TorTunes.Core.Library.IVolumeLocator
{
    private const string Prefix = "win-serial:";

    public string? IdOf(string path) => VolumeInfo.GetSerial(path) is { } serial ? Id(serial) : null;

    public string? RootOf(string volumeId) =>
        volumeId.StartsWith(Prefix, StringComparison.Ordinal)
            ? VolumeInfo.List().FirstOrDefault(v => Id(v.Serial) == volumeId)?.RootPath
            : null;

    private static string Id(uint serial) => Prefix + serial.ToString("X8");
}
