using TorTunes.Core.Data;

namespace TorTunes.Core.Library;

/// <summary>
/// Watches every library root and feeds changed paths to the scanner, debounced so a burst of
/// changes (copying an album in) becomes one refresh.
/// </summary>
public sealed class LibraryWatcher : IDisposable
{
    private readonly LibraryScanner _scanner;
    private readonly RootRepository _roots;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private readonly Timer _timer;
    private readonly TimeSpan _debounce;

    public LibraryWatcher(LibraryDb db, LibraryScanner scanner, TimeSpan? debounce = null)
    {
        _scanner = scanner;
        _roots = new RootRepository(db);
        _debounce = debounce ?? TimeSpan.FromSeconds(1.5);
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>(Re)creates watchers for the current set of roots.</summary>
    public void Restart()
    {
        StopWatchers();
        foreach (var root in _roots.GetAll())
        {
            if (!Directory.Exists(root.Path)) continue;
            var w = new FileSystemWatcher(root.Path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            w.Created += (_, e) => Queue(e.FullPath);
            w.Changed += (_, e) => Queue(e.FullPath);
            w.Deleted += (_, e) => Queue(e.FullPath);
            w.Renamed += (_, e) => { Queue(e.OldFullPath); Queue(e.FullPath); };
            w.Error += (_, _) => _ = _scanner.ScanAllAsync(); // buffer overflow: fall back to a full rescan
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    private void Queue(string path)
    {
        // TorTunes' own files on the library disk (playlists, ids) are not music: their writes must not trigger a refresh.
        if (path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(Home.HomeFile.FolderName, StringComparer.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            _pending.Add(path);
            _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush()
    {
        string[] batch;
        lock (_lock)
        {
            batch = [.. _pending];
            _pending.Clear();
        }
        if (batch.Length == 0) return;
        try { _scanner.RefreshFiles(batch); }
        catch { /* next event or manual rescan will catch up */ }
    }

    private void StopWatchers()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }

    public void Dispose()
    {
        StopWatchers();
        _timer.Dispose();
    }
}
