using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public static class SelectionResolver
{
    /// <summary>
    /// The tracks a selection currently means. Artists include albums added later; playlists contribute their
    /// current contents; exclusions only remove things included through an artist or album.
    /// </summary>
    public static List<Track> Resolve(Selection s, IReadOnlyList<Track> library, Func<long, IReadOnlyList<Track>> playlistTracks)
    {
        var artists = s.Artists.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var albums = s.Albums.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tracks = s.Tracks.ToHashSet(StringComparer.Ordinal);
        var exAlbums = s.ExcludedAlbums.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exTracks = s.ExcludedTracks.ToHashSet(StringComparer.Ordinal);

        var result = new Dictionary<long, Track>();
        foreach (var t in library)
        {
            var key = PathUtil.Key(t.Path);
            var albumKey = Grouping.AlbumKey(t);
            bool viaGroup = s.All || artists.Contains(Grouping.ArtistOf(t)) || albums.Contains(albumKey);
            bool excluded = exTracks.Contains(key) || (exAlbums.Contains(albumKey) && !albums.Contains(albumKey));
            if ((viaGroup && !excluded) || tracks.Contains(key))
                result[t.Id] = t;
        }
        foreach (var id in s.Playlists)
            foreach (var t in playlistTracks(id))
                result[t.Id] = t;
        return result.Values.ToList();
    }
}
