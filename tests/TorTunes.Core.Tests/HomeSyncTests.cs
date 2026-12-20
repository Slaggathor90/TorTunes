using TorTunes.Core.Home;

namespace TorTunes.Core.Tests;

public class HomeSyncTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-home-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class Fake(string name = "f.json") : IHomeDomain
    {
        public Dictionary<string, HomeItem> Items = [];
        public string FileName => name;
        public IReadOnlyList<HomeItem> Export() => Items.Values.ToList();
        public void Import(IReadOnlyList<HomeItem> newer) { foreach (var i in newer) Items[i.Key] = i; }
        public void Put(string key, long at, string v = "{}", bool deleted = false) => Items[key] = new HomeItem(key, at, deleted, v);
    }

    [Fact]
    public void First_sync_writes_everything_to_the_disk()
    {
        var a = new Fake(); a.Put("x", 1); a.Put("y", 2);
        Assert.Equal(HomeOutcome.Wrote, HomeSync.Sync(_dir, "pc", a));
        var read = HomeFile.Read(Path.Combine(_dir, "f.json"));
        Assert.Equal(HomeReadState.Ok, read.State);
        Assert.Equal(2, read.Items.Count);
    }

    [Fact]
    public void Another_computer_takes_what_the_disk_has_and_a_second_sync_changes_nothing()
    {
        var pc = new Fake(); pc.Put("x", 5, "{\"n\":1}");
        HomeSync.Sync(_dir, "pc", pc);
        var mac = new Fake();
        Assert.Equal(HomeOutcome.Took, HomeSync.Sync(_dir, "mac", mac));
        Assert.Equal("{\"n\":1}", mac.Items["x"].ValueJson);
        Assert.Equal(HomeOutcome.Unchanged, HomeSync.Sync(_dir, "mac", mac));
        Assert.Equal(HomeOutcome.Unchanged, HomeSync.Sync(_dir, "pc", pc));
    }

    /// <summary>A domain that skips some items on import (e.g. plays of songs this computer doesn't have).</summary>
    private sealed class Skipping : IHomeDomain
    {
        public Dictionary<string, HomeItem> Items = [];
        public string FileName => "f.json";
        public IReadOnlyList<HomeItem> Export() => Items.Values.ToList();
        public void Import(IReadOnlyList<HomeItem> newer) { foreach (var i in newer.Where(i => i.Key != "skip")) Items[i.Key] = i; }
    }

    [Fact]
    public void Items_the_import_skips_do_not_count_as_taken_so_every_pass_is_not_a_change()
    {
        var pc = new Fake(); pc.Put("skip", 1); pc.Put("ok", 2);
        HomeSync.Sync(_dir, "pc", pc);
        var mac = new Skipping();
        Assert.Equal(HomeOutcome.Took, HomeSync.Sync(_dir, "mac", mac));
        Assert.Equal(HomeOutcome.Unchanged, HomeSync.Sync(_dir, "mac", mac));
    }

    [Fact]
    public void Both_changed_different_items_keeps_both()
    {
        var pc = new Fake(); pc.Put("a", 1); HomeSync.Sync(_dir, "pc", pc);
        var mac = new Fake(); HomeSync.Sync(_dir, "mac", mac);
        pc.Put("b", 10); mac.Put("c", 11);
        HomeSync.Sync(_dir, "pc", pc);
        Assert.Equal(HomeOutcome.Both, HomeSync.Sync(_dir, "mac", mac));
        HomeSync.Sync(_dir, "pc", pc);
        Assert.Equal(["a", "b", "c"], pc.Items.Keys.Order());
        Assert.Equal(["a", "b", "c"], mac.Items.Keys.Order());
    }

    [Fact]
    public void The_newer_edit_wins_and_a_tie_settles_the_same_on_both()
    {
        var pc = new Fake(); pc.Put("a", 1, "\"old\""); HomeSync.Sync(_dir, "pc", pc);
        var mac = new Fake(); HomeSync.Sync(_dir, "mac", mac);
        mac.Put("a", 9, "\"new\""); HomeSync.Sync(_dir, "mac", mac);
        HomeSync.Sync(_dir, "pc", pc);
        Assert.Equal("\"new\"", pc.Items["a"].ValueJson);

        pc.Put("t", 20, "\"pc\""); mac.Put("t", 20, "\"mac\"");
        HomeSync.Sync(_dir, "pc", pc);
        HomeSync.Sync(_dir, "mac", mac);
        HomeSync.Sync(_dir, "pc", pc);
        Assert.Equal(mac.Items["t"].ValueJson, pc.Items["t"].ValueJson);
        Assert.Equal(HomeOutcome.Unchanged, HomeSync.Sync(_dir, "mac", mac));
        Assert.Equal(HomeOutcome.Unchanged, HomeSync.Sync(_dir, "pc", pc));
    }

    [Fact]
    public void A_deletion_travels_and_does_not_come_back()
    {
        var pc = new Fake(); pc.Put("list", 1); HomeSync.Sync(_dir, "pc", pc);
        var mac = new Fake(); HomeSync.Sync(_dir, "mac", mac);
        mac.Put("list", 5, "{}", deleted: true); HomeSync.Sync(_dir, "mac", mac);
        HomeSync.Sync(_dir, "pc", pc);
        Assert.True(pc.Items["list"].Deleted);
        HomeSync.Sync(_dir, "pc", pc); HomeSync.Sync(_dir, "mac", mac);
        Assert.True(mac.Items["list"].Deleted);
        Assert.True(HomeFile.Read(Path.Combine(_dir, "f.json")).Items.Single().Deleted);
    }

    [Fact]
    public void A_damaged_file_is_left_alone()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "f.json");
        File.WriteAllText(path, "{ not json");
        var pc = new Fake(); pc.Put("a", 1);
        Assert.Equal(HomeOutcome.Blocked, HomeSync.Sync(_dir, "pc", pc));
        Assert.Equal("{ not json", File.ReadAllText(path));
    }

    [Fact]
    public void A_file_from_a_newer_format_is_left_alone()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "f.json");
        var text = "{\"format\":99,\"items\":[]}";
        File.WriteAllText(path, text);
        var pc = new Fake(); pc.Put("a", 1);
        Assert.Equal(HomeOutcome.Blocked, HomeSync.Sync(_dir, "pc", pc));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void The_previous_version_is_kept_as_bak_and_no_temp_files_stay()
    {
        var pc = new Fake(); pc.Put("a", 1); HomeSync.Sync(_dir, "pc", pc);
        pc.Put("b", 2); HomeSync.Sync(_dir, "pc", pc);
        Assert.True(File.Exists(Path.Combine(_dir, "f.json.bak")));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
    }
}
