using TorTunes.Core.Data;
using TorTunes.Shared;

namespace TorTunes.Shared.Tests;

public class FavoritesServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tortunes-shared-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDb _db;

    public FavoritesServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDb(Path.Combine(_dir, "test.db"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Hearting_a_song_is_remembered_and_raises_Changed_once()
    {
        var svc = new FavoritesService(new FakeUi(), _db);
        var raised = 0;
        svc.Changed += (_, _) => raised++;

        svc.Set(FavoriteType.Track, ["t_1", "t_2"], true);

        Assert.True(svc.IsFavorite(FavoriteType.Track, "t_1"));
        Assert.True(svc.IsFavorite(FavoriteType.Track, "t_2"));
        Assert.Equal(1, raised);
        // a new service reads it back from the database
        Assert.True(new FavoritesService(new FakeUi(), _db).IsFavorite(FavoriteType.Track, "t_1"));
    }

    [Fact]
    public void Setting_what_is_already_set_changes_nothing()
    {
        var svc = new FavoritesService(new FakeUi(), _db);
        svc.Set(FavoriteType.Album, ["al_1"], true);
        var raised = 0;
        svc.Changed += (_, _) => raised++;
        svc.Set(FavoriteType.Album, ["al_1"], true);
        svc.Set(FavoriteType.Album, ["al_9"], false);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Blank_ids_are_ignored_and_toggle_flips()
    {
        var svc = new FavoritesService(new FakeUi(), _db);
        svc.Set(FavoriteType.Artist, ["", "ar_1"], true);
        Assert.False(svc.IsFavorite(FavoriteType.Artist, ""));
        svc.Toggle(FavoriteType.Artist, "ar_1");
        Assert.False(svc.IsFavorite(FavoriteType.Artist, "ar_1"));
    }

    [Fact]
    public void From_another_thread_the_Changed_event_waits_for_the_interface_thread()
    {
        var ui = new FakeUi { OnUiThread = false, RunImmediately = false };
        var svc = new FavoritesService(ui, _db);
        var raised = 0;
        svc.Changed += (_, _) => raised++;

        svc.Set(FavoriteType.Track, ["t_1"], true);
        Assert.Equal(0, raised);
        Assert.Equal(1, ui.Queued);

        ui.RunQueued();
        Assert.Equal(1, raised);
    }
}
