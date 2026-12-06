using TorTunes.Core.Audio;

namespace TorTunes.Core.Tests;

public class FfmpegLocatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-ff-" + Guid.NewGuid().ToString("N"));

    public FfmpegLocatorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Fake(params string[] parts)
    {
        var folder = Path.Combine([_dir, .. parts]);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, FfmpegLocator.FileName());
        File.WriteAllText(file, "x");
        return file;
    }

    [Fact]
    public void File_name_follows_the_system()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg", FfmpegLocator.FileName());
        Assert.Equal(FfmpegLocator.FileName(), FfmpegLocator.FileName("ffmpeg.exe"));
    }

    [Fact]
    public void The_downloaded_copy_wins_over_tools_next_to_the_app()
    {
        var downloaded = Fake("data", "ffmpeg");
        Fake("app", "tools");
        Assert.Equal(downloaded, FfmpegLocator.Find("ffmpeg", Path.Combine(_dir, "data", "ffmpeg"), Path.Combine(_dir, "app")));
    }

    [Fact]
    public void Tools_next_to_the_app_are_found_from_a_subfolder()
    {
        var tools = Fake("app", "tools");
        var found = FfmpegLocator.Find("ffmpeg", null, Path.Combine(_dir, "app", "bin", "x64"));
        Assert.Equal(tools, found);
    }

    [Fact]
    public void A_missing_downloaded_folder_is_ignored()
    {
        var tools = Fake("app", "tools");
        Assert.Equal(tools, FfmpegLocator.Find("ffmpeg", Path.Combine(_dir, "nothing-here"), Path.Combine(_dir, "app")));
    }
}
