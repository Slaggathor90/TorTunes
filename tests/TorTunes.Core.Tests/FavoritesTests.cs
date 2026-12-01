using TorTunes.Core.Data;

namespace TorTunes.Core.Tests;

/// <summary>Favorites in the database and the merge rule with the card (JM21-PLAN step 2).</summary>
public class FavoritesTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FavoritesRepository _favs;

    public FavoritesTests() => _favs = new FavoritesRepository(new LibraryDb(_dir.Sub("db", "library.db")));

    public void Dispose() => _dir.Dispose();

    private static readonly DateTime T0 = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
    private static FavoriteItem Item(string type, string uid, bool fav, DateTime at) => new(type, uid, fav, at.Ticks);

    [Fact]
    public void Set_and_get()
    {
        Assert.False(_favs.IsFavorite(FavoriteType.Track, "t_1"));
        _favs.Set(FavoriteType.Track, "t_1", true, T0);
        Assert.True(_favs.IsFavorite(FavoriteType.Track, "t_1"));
        Assert.False(_favs.IsFavorite(FavoriteType.Album, "t_1")); // type is part of the key
        var item = _favs.Get(FavoriteType.Track, "t_1")!;
        Assert.Equal(T0.Ticks, item.ChangedTicks);
    }

    [Fact]
    public void Set_uses_the_current_utc_time_in_whole_seconds()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        _favs.Set(FavoriteType.Album, "al_1", true);
        var ticks = _favs.Get(FavoriteType.Album, "al_1")!.ChangedTicks;
        Assert.InRange(ticks, before.Ticks, DateTime.UtcNow.Ticks);
        Assert.Equal(0, ticks % TimeSpan.TicksPerSecond);
    }

    [Fact]
    public void Unfavoriting_keeps_the_item_so_the_removal_syncs()
    {
        _favs.Set(FavoriteType.Artist, "ar_1", true, T0);
        _favs.Set(FavoriteType.Artist, "ar_1", false, T0.AddMinutes(1));
        var item = Assert.Single(_favs.GetAll());
        Assert.False(item.Favorite);
        Assert.Equal(T0.AddMinutes(1).Ticks, item.ChangedTicks);
    }

    [Fact]
    public void Merge_newer_wins_per_item()
    {
        var desktop = new[] { Item("track", "t_1", true, T0), Item("album", "al_1", false, T0.AddMinutes(5)) };
        var card = new[] { Item("track", "t_1", false, T0.AddMinutes(1)), Item("album", "al_1", true, T0.AddMinutes(4)) };
        var merged = FavoritesRepository.Merge(desktop, card).ToDictionary(i => (i.Type, i.Uid));
        Assert.False(merged[("track", "t_1")].Favorite);  // card newer
        Assert.False(merged[("album", "al_1")].Favorite); // desktop newer
        Assert.Equal(T0.AddMinutes(1).Ticks, merged[("track", "t_1")].ChangedTicks);
    }

    [Fact]
    public void Merge_tie_goes_to_the_desktop()
    {
        var merged = FavoritesRepository.Merge([Item("track", "t_1", true, T0)], [Item("track", "t_1", false, T0)]);
        Assert.True(Assert.Single(merged).Favorite);
    }

    [Fact]
    public void Merge_keeps_items_found_on_only_one_side_including_unfavorites()
    {
        var merged = FavoritesRepository.Merge([Item("track", "t_1", true, T0)], [Item("artist", "ar_9", false, T0)]);
        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, i => i is { Type: "artist", Uid: "ar_9", Favorite: false });
    }

    [Fact]
    public void MergeFrom_saves_the_result_and_counts_what_came_from_the_card()
    {
        _favs.Set(FavoriteType.Track, "t_1", true, T0);
        _favs.Set(FavoriteType.Track, "t_2", true, T0.AddMinutes(10));
        var changed = _favs.MergeFrom([
            Item("track", "t_1", false, T0.AddMinutes(1)), // newer on the card: wins
            Item("track", "t_2", false, T0),               // older on the card: ignored
            Item("album", "al_3", true, T0),               // only on the card: added
            Item("track", "t_1", false, T0.AddMinutes(1)) with { Type = "playlist" }, // unknown type: ignored
        ]);
        Assert.Equal(2, changed);
        Assert.False(_favs.IsFavorite(FavoriteType.Track, "t_1"));
        Assert.True(_favs.IsFavorite(FavoriteType.Track, "t_2"));
        Assert.True(_favs.IsFavorite(FavoriteType.Album, "al_3"));
        Assert.Equal(3, _favs.GetAll().Count);
    }
}
