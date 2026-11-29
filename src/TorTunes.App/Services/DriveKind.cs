using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TorTunes.App.Services;

/// <summary>
/// How many files to read at once from a drive. A spinning disk is fastest one file at a time (reading several makes
/// the head jump between them); SSDs and memory cards gain from a few in parallel.
/// </summary>
public static class DriveKind
{
    /// <summary>Files to read at once from the drive holding <paramref name="path"/>.</summary>
    public static int ReadParallelism(string path) => IsSpinning(path) switch
    {
        true => 1,
        false => 4,
        null => new DriveInfo(Path.GetPathRoot(path) ?? path) is { DriveType: DriveType.Network } ? 2 : 1, // unknown: play safe
    };

    /// <summary>True for a spinning disk, false for an SSD / flash, null if Windows won't say (network drives, etc.).</summary>
    public static bool? IsSpinning(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is not { Length: >= 2 } || root[1] != ':') return null; // UNC paths: no device to ask
            using var handle = CreateFile($@"\\.\{root[..2]}", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var query = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = PropertyStandardQuery };
            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    out DEVICE_SEEK_PENALTY_DESCRIPTOR result, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out _, IntPtr.Zero))
                return null;
            return result.IncursSeekPenalty != 0;
        }
        catch (Exception) { return null; }
    }

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7, PropertyStandardQuery = 0;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)] public byte IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref STORAGE_PROPERTY_QUERY input, int inputSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR output, int outputSize, out int returned, IntPtr overlapped);
}
