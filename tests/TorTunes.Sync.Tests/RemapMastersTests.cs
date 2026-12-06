using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Core.Tests;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>When a library folder moves to a new drive letter, synced songs follow it (so they aren't copied again).</summary>
public class RemapMastersTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Masters_in_the_moved_folder_get_the_new_path_and_others_stay()
    {
        var store = new SyncStore(new LibraryDb(_dir.Sub("library.db")));
        ManifestEntry Entry(string dest, string master) => new()
        {
            DestPath = dest, MasterRelPath = dest, MasterKey = PathUtil.Key(master), SyncedAt = DateTime.UtcNow,
        };
        store.Upsert("p1", Entry("A/01.flac", TestPaths.Win(@"D:\Music\A\01.flac")));
        store.Upsert("p1", Entry("B/01.flac", TestPaths.Win(@"D:\Musicals\B\01.flac"))); // another folder whose name starts the same
        store.Upsert("p2", Entry("A/01.flac", TestPaths.Win(@"D:\Music\A\01.flac")));
        store.Upsert("p2", Entry("C/01.flac", TestPaths.Win(@"C:\Other\C\01.flac")));

        var n = store.RemapMasters(TestPaths.Win(@"D:\Music"), TestPaths.Win(@"F:\Music"));

        Assert.Equal(2, n);
        var p1 = store.GetManifest("p1").ToDictionary(e => e.DestPath, e => e.MasterKey);
        var p2 = store.GetManifest("p2").ToDictionary(e => e.DestPath, e => e.MasterKey);
        Assert.Equal(PathUtil.Key(TestPaths.Win(@"F:\Music\A\01.flac")), p1["A/01.flac"]);
        Assert.Equal(PathUtil.Key(TestPaths.Win(@"D:\Musicals\B\01.flac")), p1["B/01.flac"]);
        Assert.Equal(PathUtil.Key(TestPaths.Win(@"F:\Music\A\01.flac")), p2["A/01.flac"]);
        Assert.Equal(PathUtil.Key(TestPaths.Win(@"C:\Other\C\01.flac")), p2["C/01.flac"]);
    }
}
