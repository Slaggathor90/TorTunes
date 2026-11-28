using TorTunes.Core.Models;

namespace TorTunes.Core.Library;

public sealed class Album
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public int Year => Tracks.Select(t => t.Year).Where(y => y > 0).DefaultIfEmpty(0).Max();
    public string Genre => Tracks.GroupBy(t => t.Genre).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
    public long DurationMs => Tracks.Sum(t => t.DurationMs);
    public long Size => Tracks.Sum(t => t.Size);
    public bool IsMultiDisc => Tracks.Select(t => Math.Max(1, t.DiscNo)).Distinct().Count() > 1;

    /// <summary>A track whose art represents the album (first with embedded art, else the first).</summary>
    public Track CoverTrack => Tracks.FirstOrDefault(t => t.HasCover) ?? Tracks[0];

    /// <summary>True when the tracks have different artists from the album artist (e.g. compilations, features).</summary>
    public bool HasVariousArtists => Tracks.Select(t => t.Artist).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() > 1;
}

public sealed class Artist
{
    public string Name { get; init; } = "";
    public IReadOnlyList<Album> Albums { get; init; } = [];
    public int TrackCount => Albums.Sum(a => a.Tracks.Count);
    public string Summary => $"{Albums.Count} {(Albums.Count == 1 ? "album" : "albums")} · {TrackCount} {(TrackCount == 1 ? "song" : "songs")}";
}

public static class Grouping
{
    public const string UnknownArtist = "Unknown Artist";
    public const string UnknownAlbum = "Unknown Album";

    private static readonly StringComparer Cmp = StringComparer.CurrentCultureIgnoreCase;

    public static string ArtistOf(Track t) => string.IsNullOrWhiteSpace(t.GroupArtist) ? UnknownArtist : t.GroupArtist.Trim();
    public static string AlbumOf(Track t) => string.IsNullOrWhiteSpace(t.Album) ? UnknownAlbum : t.Album.Trim();
    public static string AlbumKey(Track t) => $"{ArtistOf(t).ToUpperInvariant()}\u001f{AlbumOf(t).ToUpperInvariant()}";

    /// <summary>Albums grouped by Album Artist (fallback Artist) + Album, sorted by artist then year then title.</summary>
    public static List<Album> Albums(IEnumerable<Track> tracks) =>
        tracks.GroupBy(AlbumKey)
            .Select(g => new Album
            {
                Key = g.Key,
                Title = AlbumOf(g.First()),
                Artist = ArtistOf(g.First()),
                Tracks = SortTracks(g),
            })
            .OrderBy(a => SortName(a.Artist), Cmp).ThenBy(a => a.Year).ThenBy(a => a.Title, Cmp)
            .ToList();

    public static List<Artist> Artists(IEnumerable<Album> albums) =>
        albums.GroupBy(a => a.Artist, Cmp)
            .Select(g => new Artist { Name = g.First().Artist, Albums = g.OrderBy(a => a.Year).ThenBy(a => a.Title, Cmp).ToList() })
            .OrderBy(a => SortName(a.Name), Cmp)
            .ToList();

    public static List<Track> SortTracks(IEnumerable<Track> tracks) =>
        tracks.OrderBy(t => Math.Max(1, t.DiscNo)).ThenBy(t => t.TrackNo == 0 ? int.MaxValue : t.TrackNo)
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"The Fjord Kings" sorts under F, like iTunes.</summary>
    public static string SortName(string name) =>
        name.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[4..] : name;
}
