using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Shared;

/// <summary>A heart-listed artist on the Favorites page: the artist and the id hearts are stored under.</summary>
public sealed record FavoriteArtistRow(Artist Artist, string Uid);

/// <summary>What a library item stands for as a list of songs (for dragging, playing, adding to a playlist).</summary>
public static class TrackSets
{
    /// <summary>The songs of a song, an album, an artist (all their albums), a genre or a favorite-artist row.</summary>
    public static List<Track> Of(object? item) => item switch
    {
        Track t => [t],
        Album a => a.Tracks.ToList(),
        Artist a => a.Albums.SelectMany(x => x.Tracks).ToList(),
        Genre g => g.Albums.SelectMany(x => x.Tracks).ToList(),
        FavoriteArtistRow r => r.Artist.Albums.SelectMany(x => x.Tracks).ToList(),
        _ => [],
    };
}
