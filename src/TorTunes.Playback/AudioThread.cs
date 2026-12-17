using System.Runtime.InteropServices;

namespace TorTunes.Playback;

/// <summary>
/// Gives the thread that feeds the sound card the highest priority, and registers it with Windows' multimedia
/// scheduler ("Pro Audio"), so a busy window, an import or a scan can't starve it and make the music stutter.
/// Called from inside the audio callbacks; it does its work once per thread and is a no-op after that.
/// </summary>
internal static class AudioThread
{
    private const int Highest = 2;       // THREAD_PRIORITY_HIGHEST

    [ThreadStatic] private static bool _done;

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint taskIndex);

    public static void Prioritize()
    {
        if (_done) return;
        _done = true;
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            uint index = 0;
            // MMCSS ("Pro Audio") raises the thread by itself while it runs; the plain priority is the fallback.
            if (AvSetMmThreadCharacteristics("Pro Audio", ref index) == IntPtr.Zero)
                SetThreadPriority(GetCurrentThread(), Highest);
        }
        catch (Exception) { /* tuning only: playback works without it */ }
    }
}
