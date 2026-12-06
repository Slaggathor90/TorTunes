using System.Runtime.InteropServices;

namespace TorTunes.App.Services;

/// <summary>Sends files to the Windows Recycle Bin (so "delete the originals" can be undone from there).</summary>
public sealed class WindowsTrash : ITrash
{
    public string Name => "Recycle Bin";
    public int Send(IReadOnlyList<string> paths) => RecycleBin.Send(paths);
    public void RemoveEmptyFolders(IEnumerable<string> deletedFiles, string top, bool keepTop = false) =>
        RecycleBin.RemoveEmptyFolders(deletedFiles, top, keepTop);
}

public static class RecycleBin
{
    /// <summary>Recycles the files without prompts. Returns how many no longer exist afterwards.</summary>
    public static int Send(IReadOnlyList<string> paths)
    {
        int gone = 0;
        // SHFileOperation takes a double-null-terminated list; do it in batches to keep the string sane.
        foreach (var batch in paths.Chunk(200))
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join('\0', batch) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            SHFileOperation(ref op);
            gone += batch.Count(p => !File.Exists(p));
        }
        return gone;
    }

    /// <summary>
    /// Removes folders that are now completely empty, from the deepest up, but never above <paramref name="top"/>
    /// (the folder that was imported), and with <paramref name="keepTop"/> (a library folder) not that folder either.
    /// Folders with anything left in them (cover.jpg, .cue, ...) stay.
    /// </summary>
    public static void RemoveEmptyFolders(IEnumerable<string> deletedFiles, string top, bool keepTop = false)
    {
        var dirs = deletedFiles.Select(Path.GetDirectoryName).OfType<string>()
            .Where(d => Core.PathUtil.IsSameOrInside(d, top))
            .SelectMany(d =>
            {
                var chain = new List<string>();
                for (var x = d; x != null && Core.PathUtil.IsSameOrInside(x, top); x = Path.GetDirectoryName(x)) chain.Add(x);
                return chain;
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !keepTop || Core.PathUtil.Key(d) != Core.PathUtil.Key(top))
            .OrderByDescending(d => d.Length);
        foreach (var d in dirs)
        {
            try
            {
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
