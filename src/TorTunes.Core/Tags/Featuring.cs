using System.Text.RegularExpressions;

namespace TorTunes.Core.Tags;

/// <summary>
/// Moves featured artists from the Artist tag into the title, so the artist list stays clean:
/// "Run the Jewels feat. Zack de la Rocha" / "Close Your Eyes" becomes
/// "Run the Jewels" / "Close Your Eyes (feat. Zack de la Rocha)".
/// Only explicit "feat." / "ft." / "featuring" credits count; "A &amp; B" or "A with B" are real collaborations and stay.
/// </summary>
public static partial class Featuring
{
    // "Main feat. Guest", "Main ft Guest", "Main featuring Guest", "Main (feat. Guest)", "Main [ft. Guest]"
    [GeneratedRegex(@"^(?<main>.+?)\s*[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+(?<guest>[^\)\]]+?)\s*[\)\]]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"^(?<main>.+?)\s+(?:feat\.?|ft\.?|featuring)\s+(?<guest>.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Plain();

    // A title that already credits someone: "Song (feat. X)", "Song [ft. X]", "Song feat. X".
    [GeneratedRegex(@"(?:^|[\s\(\[])(?:feat\.?|ft\.?|featuring)\s", RegexOptions.IgnoreCase)]
    private static partial Regex TitleHasFeat();

    /// <summary>Splits "Main feat. Guest" into its parts. Null when the artist has no featured credit.</summary>
    public static (string Main, string Guests)? Split(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return null;
        var m = Bracketed().Match(artist.Trim());
        if (!m.Success) m = Plain().Match(artist.Trim());
        if (!m.Success) return null;
        var main = m.Groups["main"].Value.Trim();
        var guests = m.Groups["guest"].Value.Trim();
        return main.Length == 0 || guests.Length == 0 ? null : (main, guests);
    }

    public static bool HasFeatured(string? artist) => Split(artist) != null;

    /// <summary>
    /// The new artist and title. Unchanged when the artist has no featured credit. If the title already names a
    /// featured artist, only the artist is cleaned up (no second "(feat. …)").
    /// </summary>
    public static (string Artist, string Title) MoveToTitle(string? artist, string? title)
    {
        artist ??= "";
        title ??= "";
        if (Split(artist) is not var (main, guests)) return (artist, title);
        var t = title.Trim();
        if (TitleHasFeat().IsMatch(t)) return (main, title);
        return (main, t.Length == 0 ? $"(feat. {guests})" : $"{t} (feat. {guests})");
    }
}
