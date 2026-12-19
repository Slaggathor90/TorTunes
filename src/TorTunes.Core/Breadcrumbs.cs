namespace TorTunes.Core;

/// <summary>
/// A short trail of what the app was doing, kept in <c>session.log</c>. If the app dies without a trace (a crash
/// inside Windows itself leaves nothing in errors.log), the next start copies the trail of the dead session into
/// errors.log, so the last things it did are on record. Every note goes straight to disk.
/// </summary>
public static class Breadcrumbs
{
    private const string CleanMark = "clean exit";
    private const int KeepLines = 40;
    private const long MaxBytes = 100_000;

    private static readonly object Gate = new();
    private static string? _file;
    private static string? _lastNote;

    /// <summary>Call once at start-up. Returns the trail of the previous session if it ended without a clean exit.</summary>
    public static string? Start(string folder, string version)
    {
        string? crashed = null;
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "session.log");
            if (File.Exists(file))
            {
                var lines = File.ReadAllLines(file);
                if (lines.Length > 0 && !lines[^1].Contains(CleanMark))
                    crashed = string.Join('\n', lines.TakeLast(KeepLines));
            }
            lock (Gate)
            {
                _file = file;
                File.WriteAllText(file, "");
            }
            Note($"started {version}");
        }
        catch { /* logging must never stop the app */ }
        return crashed;
    }

    /// <summary>Records what is happening now. Safe from any thread; repeated identical notes are skipped.</summary>
    public static void Note(string what)
    {
        lock (Gate)
        {
            if (_file == null || what == _lastNote) return;
            _lastNote = what;
            try
            {
                var f = new FileInfo(_file);
                if (f.Exists && f.Length > MaxBytes)
                    File.WriteAllLines(_file, File.ReadAllLines(_file).TakeLast(KeepLines));
                File.AppendAllText(_file, $"[{DateTime.Now:HH:mm:ss.fff}] {what}\n");
            }
            catch { }
        }
    }

    /// <summary>Call when the app closes on purpose, so the next start knows this session didn't crash.</summary>
    public static void CleanExit()
    {
        _lastNote = null;
        Note(CleanMark);
        lock (Gate) _file = null;
    }
}
