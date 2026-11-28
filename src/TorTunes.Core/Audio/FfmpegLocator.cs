namespace TorTunes.Core.Audio;

/// <summary>Finds ffmpeg/ffprobe: tools\ next to the app, then the repo's tools\, then PATH (incl. winget links).</summary>
public static class FfmpegLocator
{
    public static string? Find(string exe = "ffmpeg")
    {
        var name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe";

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tools", name);
            if (File.Exists(candidate)) return candidate;
        }

        var paths = new List<string>();
        paths.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            paths.AddRange((Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"));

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

    public static string Require(string exe = "ffmpeg") =>
        Find(exe) ?? throw new FileNotFoundException($"{exe}.exe not found. Put it in the tools folder or install it with: winget install Gyan.FFmpeg");
}
