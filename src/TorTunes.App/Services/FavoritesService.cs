using Microsoft.UI.Dispatching;
using TorTunes.Core.Data;
using TorTunes.Core.Models;

namespace TorTunes.App.Services;

/// <summary>
/// Favorites for the UI: songs, albums and artists by stable id, kept in memory for quick lookups while lists draw.
/// They live only in the database, never in tags (CLAUDE.md rule 2a). <see cref="Changed"/> fires on the UI thread
/// after every change, including favorites brought back from the JM21 by a sync.
/// </summary>
public sealed class FavoritesService
{
    private readonly DispatcherQueue _ui;
    private readonly FavoritesRepository _repo;
    private Dictionary<string, HashSet<string>> _ids = [];

    public event EventHandler? Changed;

    public FavoritesService(DispatcherQueue ui, LibraryDb db)
    {
        _ui = ui;
        _repo = new FavoritesRepository(db);
        Load();
    }

    private void Load() => _ids = new[] { FavoriteType.Track, FavoriteType.Album, FavoriteType.Artist }
        .ToDictionary(t => t, _repo.FavoriteIds);

    /// <summary>Reads the database again (after a sync merged favorites from the card) and refreshes the UI.</summary>
    public void Reload()
    {
        Load();
        Raise();
    }

    public bool IsFavorite(string type, string uid) => uid.Length > 0 && _ids.TryGetValue(type, out var set) && set.Contains(uid);

    public bool IsFavorite(Track t) => IsFavorite(FavoriteType.Track, t.Uid);

    /// <summary>Hearts or un-hearts these items (one type), stamped with the current time.</summary>
    public void Set(string type, IEnumerable<string> uids, bool favorite)
    {
        var set = _ids[type];
        bool any = false;
        foreach (var uid in uids.Where(u => u.Length > 0).Distinct())
        {
            if (set.Contains(uid) == favorite) continue;
            _repo.Set(type, uid, favorite);
            if (favorite) set.Add(uid); else set.Remove(uid);
            any = true;
        }
        if (any) Raise();
    }

    public void Toggle(string type, string uid) => Set(type, [uid], !IsFavorite(type, uid));

    private void Raise()
    {
        if (_ui.HasThreadAccess) Changed?.Invoke(this, EventArgs.Empty);
        else _ui.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));
    }
}
