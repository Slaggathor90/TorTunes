using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Home;
using TorTunes.Core.Library;
using TorTunes.Core.Tests;
using TorTunes.Sync.Models;

namespace TorTunes.Sync.Tests;

/// <summary>
/// A card synced from one computer is recognised by another that shares the library disk: nothing is copied, replaced
/// or deleted again. Two simulated computers (two databases), one library folder, one card folder.
/// </summary>
public class CardAdoptionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _lib;
    private readonly string _card;

    public CardAdoptionTests()
    {
        _lib = _dir.Sub("Disk", "Music");
        _card = _dir.Sub("Card");
        Directory.CreateDirectory(_card);
        for (int i = 1; i <= 3; i++)
            TestAudio.Make(Path.Combine(_lib, $"0{i}.flac"), "flac", 44100, 16, 300 + i * 100, 1.0, title: $"Song {i}", artist: "Band", album: "First", track: i);
    }

    public void Dispose() => _dir.Dispose();

    private sealed class Machine(LibraryDb db, IReadOnlyList<Core.Models.LibraryRoot> roots, string name, string work)
    {
        public LibraryDb Db => db;
        public SyncStore Store { get; } = new(db);
        public TrackRepository Tracks { get; } = new(db);
        public PlaylistRepository Playlists { get; } = new(db);

        public void HomeSync()
        {
            var folder = HomeFile.FolderOf(roots[0].Path);
            HomeSync_(folder, new IdMapDomain(db, roots));
            HomeSync_(folder, new PlaylistsDomain(db));
            HomeSync_(folder, new PresetsDomain(Store));
        }

        private void HomeSync_(string folder, IHomeDomain d) => Core.Home.HomeSync.Sync(folder, name, d);

        public SyncPlan Plan(Preset preset, string card, bool withUids = true)
        {
            var lib = Tracks.GetAll();
            var byId = lib.ToDictionary(t => t.Id);
            var manifest = ManifestFile.LoadForSync(Store, preset, SyncPlanner.TargetDir(card, preset), lib);
            return SyncPlanner.Plan(preset, card, lib, id => Playlists.GetTracks(id, byId), manifest, new Big(),
                favorites: new FavoritesRepository(db).GetAll(), playlistName: id => Playlists.Get(id)?.Name,
                playlistUid: withUids ? id => Playlists.Get(id)?.Uid : null);
        }

        public Task<SyncResult> Run(SyncPlan plan) =>
            new SyncEngine(Store, new Converter(FfmpegLocator.Require()), Path.Combine(work, "work"), Path.Combine(work, "logs"))
            { ManifestFlushInterval = TimeSpan.Zero }.RunAsync(plan);
    }

    private sealed class Big : IStorageInfo
    {
        public (long Free, long Total) Get(string path) => (100L << 30, 128L << 30);
    }

    private async Task<Machine> Connect(string name)
    {
        var db = new LibraryDb(_dir.Sub(name, "library.db"));
        var roots = new[] { new RootRepository(db).Add(_lib) };
        IdMapDomain.LoadHints(db, roots);
        await new LibraryScanner(db).ScanAllAsync();
        return new Machine(db, roots, name, _dir.Sub(name, "run"));
    }

    private static Preset CardPreset(string card, long playlistId) => new()
    {
        Name = "JM21",
        Destination = new Destination { Kind = DestinationKind.Folder, FolderPath = card },
        Selection = new Selection { All = true, Playlists = [playlistId] },
        ExportPlaylists = true,
        Profile = new ConversionProfile { MaxBitDepth = 16, MaxSampleRate = 48000 },
    };

    private static void AssertNothingToDo(SyncPlan plan)
    {
        Assert.All(plan.Items, i => Assert.Equal(PlanAction.Unchanged, i.Action));
        Assert.All(plan.Playlists, p => Assert.Equal(PlanAction.Unchanged, p.Action));
    }

    [Fact]
    public async Task A_second_computer_adopts_a_card_the_first_one_synced_and_changes_nothing()
    {
        var pc = await Connect("pc");
        var list = pc.Playlists.Create("Run", pc.Tracks.GetAll().Select(t => t.Id));
        var preset = CardPreset(_card, list.Id);
        pc.Store.SavePreset(preset);
        pc.HomeSync();
        var first = await pc.Run(pc.Plan(preset, _card));
        Assert.Equal(0, first.Failed);
        Assert.Equal(3, first.Added);
        Assert.Equal(1, first.Playlists);

        // The Mac has its own playlist first, so its local playlist numbers differ from the PC's.
        var mac = await Connect("mac");
        mac.Playlists.Create("Mac only", mac.Tracks.GetAll().Take(1).Select(t => t.Id));
        mac.HomeSync();
        var mine = Assert.Single(mac.Store.GetPresets());
        Assert.Equal(preset.Id, mine.Id);
        mine.Destination = new Destination { Kind = DestinationKind.Folder, FolderPath = _card }; // "this is the card"
        mac.Store.SavePreset(mine);
        Assert.NotEqual(list.Id, mac.Playlists.GetAll().Single(p => p.Uid == list.Uid).Id);

        var plan = mac.Plan(mine, _card);
        AssertNothingToDo(plan);
        Dictionary<string, DateTime> Stamps() => Directory.GetFiles(_card, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".flac") || f.EndsWith(".m3u8")).ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f));
        var before = Stamps();
        Assert.Equal(4, before.Count);

        var r = await mac.Run(plan);
        Assert.Equal((0, 0, 0, 0, 0, 0, 0), (r.Added, r.Replaced, r.TagUpdates, r.Moved, r.Repaired, r.Deleted, r.Failed));
        Assert.Equal(0, r.Playlists);
        Assert.Equal(before, Stamps()); // no song or playlist file was touched

        // And back again: the PC still sees an up-to-date card after the Mac has been on it.
        AssertNothingToDo(pc.Plan(preset, _card));
    }

    [Fact]
    public async Task An_older_manifest_with_per_computer_playlist_numbers_is_re_keyed_once()
    {
        var pc = await Connect("pc");
        var list = pc.Playlists.Create("Run", pc.Tracks.GetAll().Select(t => t.Id));
        var preset = CardPreset(_card, list.Id);
        pc.Store.SavePreset(preset);
        await pc.Run(pc.Plan(preset, _card, withUids: false)); // how older versions wrote the manifest
        Assert.Equal(SyncPlanner.PlaylistKey(list.Id), Assert.Single(pc.Store.GetManifest(preset.Id), e => e.Kind == EntryKind.Playlist).MasterRelPath);

        var plan = pc.Plan(preset, _card);
        Assert.Equal(PlanAction.Replace, Assert.Single(plan.Playlists).Action);
        var r = await pc.Run(plan);
        Assert.Equal(0, r.Failed);
        Assert.Equal(SyncPlanner.PlaylistKey(list.Id, list.Uid), Assert.Single(pc.Store.GetManifest(preset.Id), e => e.Kind == EntryKind.Playlist).MasterRelPath);
        AssertNothingToDo(pc.Plan(preset, _card));
    }
}
