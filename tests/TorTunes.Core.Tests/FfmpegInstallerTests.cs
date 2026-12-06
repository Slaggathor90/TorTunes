using System.IO.Compression;
using System.Net;
using TorTunes.Core.Audio;

namespace TorTunes.Core.Tests;

public class FfmpegInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-ffi-" + Guid.NewGuid().ToString("N"));

    public FfmpegInstallerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeHandler(byte[] body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
    }

    private byte[] MakeZip(string entryName, string content = "fake ffmpeg")
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = z.CreateEntry(entryName);
            using var w = new StreamWriter(e.Open());
            w.Write(content);
        }
        return ms.ToArray();
    }

    private static string Sha(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();

    private FfmpegRelease Release(byte[] zip, string? sha = null) => new("9.1", new Uri("https://example.test/ffmpeg.zip"), sha ?? Sha(zip));

    [Fact]
    public async Task A_matching_download_is_installed_and_the_temp_files_are_gone()
    {
        var zip = MakeZip("ffmpeg-9.1/" + FfmpegLocator.FileName());
        var folder = Path.Combine(_dir, "data", "ffmpeg");
        var path = await new FfmpegInstaller(new HttpClient(new FakeHandler(zip))).InstallAsync(Release(zip), folder);

        Assert.Equal(FfmpegInstaller.InstalledPath(folder), path);
        Assert.Equal("fake ffmpeg", File.ReadAllText(path));
        Assert.Equal("9.1", File.ReadAllText(Path.Combine(folder, "VERSION.txt")).Trim());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "data"), ".ffmpeg-download-*"));
    }

    [Fact]
    public async Task A_wrong_checksum_installs_nothing_and_keeps_the_old_copy()
    {
        var folder = Path.Combine(_dir, "data", "ffmpeg");
        Directory.CreateDirectory(folder);
        File.WriteAllText(FfmpegInstaller.InstalledPath(folder), "old");
        var zip = MakeZip(FfmpegLocator.FileName(), "new");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new FfmpegInstaller(new HttpClient(new FakeHandler(zip))).InstallAsync(Release(zip, new string('0', 64)), folder));

        Assert.Equal("old", File.ReadAllText(FfmpegInstaller.InstalledPath(folder)));
    }

    [Fact]
    public async Task A_zip_without_ffmpeg_is_refused()
    {
        var zip = MakeZip("readme.txt");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new FfmpegInstaller(new HttpClient(new FakeHandler(zip))).InstallAsync(Release(zip), Path.Combine(_dir, "ff")));
    }

    [Fact]
    public async Task Paths_that_climb_out_of_the_folder_are_refused()
    {
        var zip = MakeZip("../evil.txt");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new FfmpegInstaller(new HttpClient(new FakeHandler(zip))).InstallAsync(Release(zip), Path.Combine(_dir, "ff")));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));
    }

    [Fact]
    public async Task A_failed_download_is_an_error_and_leaves_nothing_behind()
    {
        var folder = Path.Combine(_dir, "ff");
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new FfmpegInstaller(new HttpClient(new FakeHandler([], HttpStatusCode.NotFound))).InstallAsync(Release([1]), folder));
        Assert.False(Directory.Exists(folder));
    }
}

/// <summary>Checks the real published release. Runs only when TORTUNES_NETWORK_TESTS=1 (needs internet).</summary>
public class FfmpegReleaseNetworkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-ffnet-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task The_published_release_downloads_verifies_and_runs()
    {
        if (Environment.GetEnvironmentVariable("TORTUNES_NETWORK_TESTS") != "1" || FfmpegRelease.Current is not { } release) return;
        using var http = new HttpClient();
        var path = await new FfmpegInstaller(http).InstallAsync(release, Path.Combine(_dir, "ffmpeg"));

        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, "-hide_banner -version")
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        var output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.Equal(0, p.ExitCode);
        Assert.Contains("ffmpeg version " + release.Version, output);
        Assert.Equal(release.Version, File.ReadAllText(Path.Combine(_dir, "ffmpeg", "VERSION.txt")).Trim());
    }
}
