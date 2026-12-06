namespace TorTunes.Core.Audio;

/// <summary>
/// Finds ffmpeg/ffprobe. Order: the app's own downloaded copy (<see cref="DownloadedFolder"/>, where "Get ffmpeg" puts
/// it), tools\ next to the app and the repo's tools\, then PATH (on Windows also winget links; on Mac also the usual
/// install folders, as a fallback only). Works on Windows and macOS.
/// </summary>
public static class FfmpegLocator
{
    /// <summary>The folder the app downloads its own ffmpeg into. Set by the app at startup; searched first.</summary>
    public static string? DownloadedFolder { get; set; }

    /// <summary>The program's file name on this system: "ffmpeg.exe" on Windows, "ffmpeg" elsewhere.</summary>
    public static string FileName(string exe = "ffmpeg")
    {
        var bare = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        return OperatingSystem.IsWindows() ? bare + ".exe" : bare;
    }

    public static string? Find(string exe = "ffmpeg") => Find(exe, DownloadedFolder, AppContext.BaseDirectory);

    /// <summary>The search itself, with the folders given (for tests).</summary>
    public static string? Find(string exe, string? downloadedFolder, string appFolder)
    {
        var name = FileName(exe);

        if (downloadedFolder != null && File.Exists(Path.Combine(downloadedFolder, name)))
            return Path.Combine(downloadedFolder, name);

        var dir = new DirectoryInfo(appFolder);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tools", name);
            if (File.Exists(candidate)) return candidate;
        }

        var paths = new List<string>();
        paths.AddRange(SplitPath(Environment.GetEnvironmentVariable("PATH")));
        if (OperatingSystem.IsWindows())
        {
            foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                paths.AddRange(SplitPath(Environment.GetEnvironmentVariable("PATH", target)));
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            paths.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        }

        foreach (var p in paths)
        {
            try
            {
                var candidate = Path.Combine(Environment.ExpandEnvironmentVariables(p.Trim('"')), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    private static IEnumerable<string> SplitPath(string? value) =>
        (value ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    public static string Require(string exe = "ffmpeg") =>
        Find(exe) ?? throw new FileNotFoundException(OperatingSystem.IsWindows()
            ? $"{FileName(exe)} not found. Use Settings → Tools to get it, put it in the tools folder, or install it with: winget install Gyan.FFmpeg"
            : $"{FileName(exe)} not found. Use Settings → Tools to get it, or put it in the tools folder.");
}
