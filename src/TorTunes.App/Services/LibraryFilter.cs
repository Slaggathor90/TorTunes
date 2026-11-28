using TorTunes.Core.Models;

namespace TorTunes.App.Services;

public static class LibraryFilter
{
    /// <summary>Every word in the query must appear in title, artist, album artist, album, genre or composer.</summary>
    public static IEnumerable<Track> Apply(IEnumerable<Track> tracks, string query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return tracks;
        return tracks.Where(t => words.All(w => Matches(t, w)));
    }

    public static bool Matches(Track t, string w) =>
        t.DisplayTitle.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        t.Artist.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        t.AlbumArtist.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        t.Album.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        t.Genre.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        t.Composer.Contains(w, StringComparison.CurrentCultureIgnoreCase);
}
