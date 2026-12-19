using TorTunes.Core;
using Xunit;

namespace TorTunes.Core.Tests;

// Breadcrumbs is static, so these tests must not run alongside each other.
[Collection("Breadcrumbs")]
public class BreadcrumbsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tt-crumbs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Breadcrumbs.CleanExit();
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void First_start_reports_nothing()
    {
        Assert.Null(Breadcrumbs.Start(_dir, "1.0"));
    }

    [Fact]
    public void Clean_exit_reports_nothing_next_time()
    {
        Breadcrumbs.Start(_dir, "1.0");
        Breadcrumbs.Note("import 1/2: a.flac");
        Breadcrumbs.CleanExit();
        Assert.Null(Breadcrumbs.Start(_dir, "1.0"));
    }

    [Fact]
    public void Dead_session_hands_back_its_trail()
    {
        Breadcrumbs.Start(_dir, "1.0");
        Breadcrumbs.Note("import 1/2: a.flac");
        Breadcrumbs.Note("import 2/2: b.flac");
        // no CleanExit: the app died
        var trail = Breadcrumbs.Start(_dir, "1.0");
        Assert.NotNull(trail);
        Assert.Contains("import 2/2: b.flac", trail);
        Assert.Null(Breadcrumbs.Start(_dir, "1.0") is { } t && t.Contains("b.flac") ? t : null); // trail is not repeated
    }

    [Fact]
    public void File_stays_small()
    {
        Breadcrumbs.Start(_dir, "1.0");
        for (int i = 0; i < 5000; i++) Breadcrumbs.Note($"step {i} " + new string('x', 50));
        Assert.True(new FileInfo(Path.Combine(_dir, "session.log")).Length < 150_000);
    }
}
