using System.Text;
using System.Text.RegularExpressions;
using TorTunes.Core.Library;
using TorTunes.Core.Models;

namespace TorTunes.Sync;

/// <summary>Builds destination paths from the preset's naming pattern, safe for FAT32/exFAT.</summary>
public static partial class PathNaming
{
    public const string DefaultPattern = "{AlbumArtist}/{Album} ({Year})/{Disc-}{Track:00} - {Title}.{ext}";

    private const int MaxSegment = 120;
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Expands the pattern for a track. Tokens: {AlbumArtist} {Artist} {Album} {Year} {Title} {Genre} {Composer}
    /// {Track} {Track:00} {Disc} {Disc-} (disc number and a dash, only for multi-disc albums) {ext}.
    /// Returns a relative path with '/' separators.
    /// </summary>
    public static string Build(string pattern, Track t, string extension, bool multiDisc)
    {
        var ext = extension.TrimStart('.');
        var segments = (string.IsNullOrWhiteSpace(pattern) ? DefaultPattern : pattern).Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>();
        for (int i = 0; i < segments.Length; i++)
        {
            bool last = i == segments.Length - 1;
            var s = TokenRegex().Replace(segments[i], m => Expand(m.Groups[1].Value, m.Groups[2].Value, t, ext, multiDisc));
            s = Tidy(s);
            if (last)
            {
                // Sanitize the name and the extension separately so the extension survives.
                var dot = s.LastIndexOf('.');
                var name = dot > 0 ? s[..dot] : s;
                var e = dot > 0 ? s[(dot + 1)..] : ext;
                name = Sanitize(name, MaxSegment - e.Length - 1);
                if (name.Length == 0) name = "Track";
                result.Add($"{name}.{Sanitize(e, 10)}");
            }
            else
            {
                s = Sanitize(s, MaxSegment);
                result.Add(s.Length == 0 ? "_" : s);
            }
        }
        return string.Join('/', result);
    }

    private static string Expand(string token, string format, Track t, string ext, bool multiDisc) => token.ToLowerInvariant() switch
    {
        "albumartist" => Grouping.ArtistOf(t),
        "artist" => string.IsNullOrWhiteSpace(t.Artist) ? Grouping.UnknownArtist : t.Artist,
        "album" => Grouping.AlbumOf(t),
        "year" => t.Year > 0 ? t.Year.ToString() : "",
        "title" => t.DisplayTitle,
        "genre" => t.Genre,
        "composer" => t.Composer,
        "track" => t.TrackNo > 0 ? (format.Length > 0 ? t.TrackNo.ToString(format) : t.TrackNo.ToString()) : "",
        "disc" => t.DiscNo > 0 ? (format.Length > 0 ? t.DiscNo.ToString(format) : t.DiscNo.ToString()) : "",
        "disc-" => multiDisc && t.DiscNo > 0 ? $"{t.DiscNo}-" : "",
        "ext" => ext,
        _ => "",
    };

    /// <summary>Cleans up after empty tokens: "Album ()" → "Album", " - Title" → "Title", double spaces.</summary>
    private static string Tidy(string s)
    {
        s = EmptyBrackets().Replace(s, "");
        s = MultiSpace().Replace(s, " ");
        s = s.Trim();
        s = LeadingDash().Replace(s, "");
        return s.Trim();
    }

    /// <summary>Replaces characters FAT32/exFAT reject, trims trailing dots/spaces, avoids reserved names.</summary>
    public static string Sanitize(string s, int maxLength)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormC))
        {
            if (c < 32 || "\"*/:<>?\\|".Contains(c)) sb.Append('_');
            else sb.Append(c);
        }
        var r = sb.ToString().Trim().TrimEnd('.', ' ');
        if (r.Length > maxLength) r = r[..maxLength].TrimEnd('.', ' ');
        var stem = r.Split('.')[0];
        if (Reserved.Contains(stem)) r = "_" + r;
        return r;
    }

    [GeneratedRegex(@"\{([A-Za-z]+-?)(?::([0#]+))?\}")]
    private static partial Regex TokenRegex();
    [GeneratedRegex(@"\(\s*\)|\[\s*\]")]
    private static partial Regex EmptyBrackets();
    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpace();
    [GeneratedRegex(@"^[-–]\s*")]
    private static partial Regex LeadingDash();
}
