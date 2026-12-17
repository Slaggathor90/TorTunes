using System.Runtime.InteropServices;

namespace TorTunes.Core;

/// <summary>
/// Playback comes before everything else. Wrap the synchronous part of any heavy job (hashing, copying, cover
/// resizing, tag writing, scanning) in <see cref="Enter"/> and Windows gives that thread the lowest CPU, disk and
/// memory priority ("background mode"), so music never waits for it. The job just runs slower.
/// Background mode belongs to one thread: use it in a block with no <c>await</c> inside.
/// </summary>
public static class BackgroundWork
{
    private const uint ModeBegin = 0x00010000; // THREAD_MODE_BACKGROUND_BEGIN
    private const uint ModeEnd = 0x00020000;   // THREAD_MODE_BACKGROUND_END

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetThreadPriority(IntPtr thread, int priority);

    /// <summary>Puts the current thread in background mode until the returned scope is disposed.</summary>
    public static Scope Enter()
    {
        if (!OperatingSystem.IsWindows()) return default;
        try { return new Scope(SetThreadPriority(GetCurrentThread(), (int)ModeBegin)); }
        catch (Exception) { return default; } // never let priority tuning break the job
    }

    public static void Run(Action work)
    {
        using var _ = Enter();
        work();
    }

    public static T Run<T>(Func<T> work)
    {
        using var _ = Enter();
        return work();
    }

    public readonly struct Scope(bool active) : IDisposable
    {
        public void Dispose()
        {
            if (!active) return;
            try { SetThreadPriority(GetCurrentThread(), (int)ModeEnd); } catch (Exception) { }
        }
    }
}
