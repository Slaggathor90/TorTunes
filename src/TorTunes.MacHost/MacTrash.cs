using System.Runtime.InteropServices;
using TorTunes.Core;
using TorTunes.Shared;

namespace TorTunes.MacHost;

/// <summary>The Mac's Trash: <c>NSFileManager trashItemAtURL</c>, so files can be put back from Finder. Never a permanent delete.</summary>
public sealed class MacTrash : ITrash
{
    public string Name => "Trash";

    public int Send(IReadOnlyList<string> paths)
    {
        int gone = 0;
        foreach (var path in paths)
        {
            try { if (File.Exists(path) || Directory.Exists(path)) TrashOne(path); }
            catch (Exception ex) { ErrorLog.Log(ex); }
            if (!File.Exists(path) && !Directory.Exists(path)) gone++;
        }
        return gone;
    }

    /// <summary>Same rule as the Windows Recycle Bin class: only folders left completely empty, never above <paramref name="top"/>.</summary>
    public void RemoveEmptyFolders(IEnumerable<string> deletedFiles, string top, bool keepTop = false)
    {
        var dirs = deletedFiles.Select(Path.GetDirectoryName).OfType<string>()
            .Where(d => PathUtil.IsSameOrInside(d, top))
            .SelectMany(d =>
            {
                var chain = new List<string>();
                for (var x = d; x != null && PathUtil.IsSameOrInside(x, top); x = Path.GetDirectoryName(x)) chain.Add(x);
                return chain;
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(d => !keepTop || PathUtil.Key(d) != PathUtil.Key(top))
            .OrderByDescending(d => d.Length);
        foreach (var d in dirs)
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // ---- Objective-C, the few calls needed ----
    private const string ObjC = "/usr/lib/libobjc.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send0(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send1(IntPtr receiver, IntPtr selector, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendTrash(IntPtr receiver, IntPtr selector, IntPtr url, IntPtr resulting, out IntPtr error);

    private static void TrashOne(string path)
    {
        NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation"); // makes NSFileManager and NSURL known
        var pool = Send0(Send0(objc_getClass("NSAutoreleasePool"), sel_registerName("alloc")), sel_registerName("init"));
        var utf8 = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            var str = Send1(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), utf8);
            var url = Send1(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), str);
            var manager = Send0(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, out _) == 0)
                throw new IOException($"The Trash refused {Path.GetFileName(path)}.");
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
            Send0(pool, sel_registerName("drain"));
        }
    }
}
