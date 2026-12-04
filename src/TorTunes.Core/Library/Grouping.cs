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

public sealed class Genre
{
    public string Name { get; init; } = "";
    public IReadOnlyList<Album> Albums { get; init; } = [];
    public int TrackCount => Albums.Sum(a => a.Tracks.Count);
    public string Summary => $"{Albums.Count} {(Albums.Count == 1 ? "album" : "albums")} · {TrackCount} {(TrackCount == 1 ? "song" : "songs")}";
}

/// <summary>A titled run of albums, like "Today" in Recently Added.</summary>
public sealed class AlbumSection
{
    public string Title { get; init; } = "";
    public IReadOnlyList<Album> Albums { get; init; } = [];
}

public static class Grouping
{
    public const string UnknownArtist = "Unknown Artist";
    public const string UnknownAlbum = "Unknown Album";
    public const string NoGenre = "No Genre";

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

    /// <summary>
    /// Songs grouped by genre (ignoring case and spaces around it; the most common spelling names the group), each with
    /// the albums that have songs in it. Sorted by name, with songs without a genre last.
    /// </summary>
    public static List<Genre> Genres(IEnumerable<Track> tracks) =>
        tracks.GroupBy(t => t.Genre?.Trim() ?? "", Cmp)
            .Select(g => new Genre
            {
                Name = g.Key.Length == 0 ? NoGenre : MostCommon(g.Select(t => t.Genre.Trim())),
                Albums = Albums(g),
            })
            .OrderBy(g => g.Name == NoGenre).ThenBy(g => g.Name, Cmp)
            .ToList();

    /// <summary>The genres in use, one spelling each (the most common), sorted: for picking a genre when editing tags.</summary>
    public static List<string> GenreNames(IEnumerable<Track> tracks) =>
        tracks.Select(t => t.Genre?.Trim() ?? "").Where(g => g.Length > 0)
            .GroupBy(g => g, Cmp).Select(MostCommon)
            .OrderBy(g => g, Cmp).ToList();

    /// <summary>When the album was last added to (its newest song's date added), in UTC ticks.</summary>
    public static long AddedTicks(Album a) => a.Tracks.Max(t => t.AddedTicks);

    /// <summary>
    /// The <paramref name="max"/> most recently added albums, newest first, in sections: Today, Yesterday, This Week,
    /// This Month, then one per month ("October 2026"). <paramref name="now"/> is local time.
    /// </summary>
    public static List<AlbumSection> RecentlyAdded(IEnumerable<Album> albums, DateTime now, int max)
    {
        var today = now.Date;
        string SectionOf(Album a)
        {
            var day = new DateTime(AddedTicks(a), DateTimeKind.Utc).ToLocalTime().Date;
            if (day >= today) return "Today";
            if (day == today.AddDays(-1)) return "Yesterday";
            if (day > today.AddDays(-7)) return "This Week";
            if (day > today.AddDays(-30)) return "This Month";
            return day.ToString("MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        }
        return albums.Where(a => a.Tracks.Count > 0 && AddedTicks(a) > 0)
            .OrderByDescending(AddedTicks).ThenBy(a => a.Title, Cmp)
            .Take(max)
            .GroupBy(SectionOf) // keeps the newest-first order, both of the sections and inside them
            .Select(g => new AlbumSection { Title = g.Key, Albums = g.ToList() })
            .ToList();
    }

    private static string MostCommon(IEnumerable<string> values) =>
        values.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

    /// <summary>
    /// Each artist's albums by release year, oldest or newest first (same year: by title), keeping the artists in the
    /// order they come. Albums without a year go last.
    /// </summary>
    public static List<Album> ByYear(IEnumerable<Album> albums, bool newestFirst)
    {
        var result = new List<Album>();
        var run = new List<Album>();
        void Flush()
        {
            var known = run.Where(a => a.Year > 0);
            result.AddRange((newestFirst ? known.OrderByDescending(a => a.Year) : known.OrderBy(a => a.Year)).ThenBy(a => a.Title, Cmp));
            result.AddRange(run.Where(a => a.Year <= 0).OrderBy(a => a.Title, Cmp));
            run.Clear();
        }
        foreach (var a in albums)
        {
            if (run.Count > 0 && !Cmp.Equals(run[0].Artist, a.Artist)) Flush();
            run.Add(a);
        }
        Flush();
        return result;
    }

    public static List<Track> SortTracks(IEnumerable<Track> tracks) =>
        tracks.OrderBy(t => Math.Max(1, t.DiscNo)).ThenBy(t => t.TrackNo == 0 ? int.MaxValue : t.TrackNo)
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"The Fjord Kings" sorts under F, like iTunes.</summary>
    public static string SortName(string name) =>
        name.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[4..] : name;
}
