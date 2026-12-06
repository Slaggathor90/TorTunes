using System.IO.Compression;
using System.Security.Cryptography;

namespace TorTunes.Core.Audio;

/// <summary>Where TorTunes' own ffmpeg build is published, and the checksum it must match.</summary>
public sealed record FfmpegRelease(string Version, Uri Url, string Sha256)
{
    /// <summary>
    /// The current build for this system, from the project's GitHub Release "ffmpeg-9.1" (Windows: scripts\package-ffmpeg.ps1,
    /// Mac: scripts/package-ffmpeg.sh). A new build means a new release and a new line here: version, link and the zip's SHA-256
    /// from SHA256SUMS.txt. Null where there is no build (Intel Macs, Linux): the app then needs ffmpeg from elsewhere.
    /// </summary>
    public static FfmpegRelease? Current { get; } =
        OperatingSystem.IsWindows() ? new("9.1", new Uri("https://github.com/Slaggathor90/TorTunes/releases/download/ffmpeg-9.1/ffmpeg-9.1-win-x64.zip"),
            "fd66085862a341e53cb45dc1419b50809318de06c6c94cff77ab9bbba1181ddb")
        : OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64
            ? new("9.1", new Uri("https://github.com/Slaggathor90/TorTunes/releases/download/ffmpeg-9.1/ffmpeg-9.1-mac-arm64.zip"),
                "6e3f3449e7096a7963594c14a9ad39de95f13f9eaf4a625c9abdbf5af6dab947")
        : null;
}

/// <summary>
/// "Get ffmpeg": downloads the release zip, checks its SHA-256 against the fixed value, unpacks it next to the app's
/// data, and only then puts it in place (a half-finished download never becomes the ffmpeg the app uses).
/// </summary>
public sealed class FfmpegInstaller(HttpClient http)
{
    public static string InstalledPath(string folder) => Path.Combine(folder, FfmpegLocator.FileName());

    /// <summary>Downloads and installs <paramref name="release"/> into <paramref name="folder"/>. Returns the path to ffmpeg.</summary>
    public async Task<string> InstallAsync(FfmpegRelease release, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            ?? throw new ArgumentException("Bad folder.", nameof(folder));
        Directory.CreateDirectory(parent);
        var work = Path.Combine(parent, ".ffmpeg-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var zip = Path.Combine(work, "ffmpeg.zip");
            await DownloadAsync(release.Url, zip, progress, ct);

            var actual = await Sha256Async(zip, ct);
            if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download doesn't match its checksum, so it was not installed. Try again, or get ffmpeg another way.");

            var unpacked = Path.Combine(work, "unpacked");
            ExtractSafely(zip, unpacked);
            var exe = Directory.EnumerateFiles(unpacked, FfmpegLocator.FileName(), SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException("The download doesn't contain ffmpeg.");

            // Replace the old copy only now that the new one is complete and verified.
            var staging = Path.Combine(work, "staged");
            Directory.CreateDirectory(staging);
            File.Move(exe, Path.Combine(staging, Path.GetFileName(exe)));
            foreach (var extra in Directory.EnumerateFiles(Path.GetDirectoryName(exe)!).Where(f => !f.EndsWith(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)))
                File.Move(extra, Path.Combine(staging, Path.GetFileName(extra)));
            File.WriteAllText(Path.Combine(staging, "VERSION.txt"), release.Version + "\n");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(staging, folder);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(InstalledPath(folder), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return InstalledPath(folder);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task DownloadAsync(Uri url, string file, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var src = await response.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(file);
        var buffer = new byte[81920];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (total > 0) progress?.Report((double)done / total.Value);
        }
    }

    public static async Task<string> Sha256Async(string file, CancellationToken ct = default)
    {
        await using var s = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).ToLowerInvariant();
    }

    /// <summary>Unzips, refusing entries that would land outside the target folder.</summary>
    private static void ExtractSafely(string zip, string target)
    {
        Directory.CreateDirectory(target);
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!dest.StartsWith(root, StringComparison.Ordinal))
                throw new InvalidDataException("The download contains an unsafe path.");
            if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }
}
