namespace TorTunes.Core.Lookup;

/// <summary>Where a candidate release was found.</summary>
public static class LookupSource
{
    public const string MusicBrainz = "MusicBrainz";
    public const string AcoustId = "AcoustID";
    public const string FileTags = "File tags";
}

/// <summary>One row in the auto-tagger's results list: a release (a specific edition of an album).</summary>
public sealed record ReleaseCandidate
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Disambiguation { get; init; } = "";
    public string ReleaseGroupId { get; init; } = "";
    public string ArtistCredit { get; init; } = "";
    /// <summary>"Album Official", "Single Official", "Album Bootleg"…</summary>
    public string Type { get; init; } = "";
    public string Country { get; init; } = "";
    public string Date { get; init; } = "";
    public string Label { get; init; } = "";
    public string Format { get; init; } = "";
    public int TrackCount { get; init; }
    public string Source { get; init; } = LookupSource.MusicBrainz;
    /// <summary>MusicBrainz search score (0–100), or for AcoustID the number of your files that matched.</summary>
    public int Score { get; init; }
    /// <summary>AcoustID only: how many of the looked-up files were found on this release.</summary>
    public int FilesMatched { get; init; }

    public int Year => LookupText.Year(Date);

    /// <summary>Album title as shown in the list, e.g. "Silent Alarm  [Digital Media]".</summary>
    public string DisplayTitle
    {
        get
        {
            var extra = string.Join(", ", new[] { Format, Disambiguation }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return extra.Length > 0 ? $"{Title}  [{extra}]" : Title;
        }
    }
}

/// <summary>Full details of a release, fetched when the user picks a candidate.</summary>
public sealed record ReleaseDetail
{
    public string Id { get; init; } = "";
    public string ReleaseGroupId { get; init; } = "";
    public string Title { get; init; } = "";
    public string ArtistCredit { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Label { get; init; } = "";
    public string Date { get; init; } = "";
    public string Country { get; init; } = "";
    public string Type { get; init; } = "";
    public string Format { get; init; } = "";
    /// <summary>Genres, most-voted first, in display form ("Indie Rock").</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<ReleaseTrack> Tracks { get; init; } = [];
    public int DiscCount { get; init; } = 1;
    public bool HasFrontCover { get; init; }

    public int Year => LookupText.Year(Date);

    public int TracksOnDisc(int disc) => Tracks.Count(t => t.Disc == disc);
}

public sealed record ReleaseTrack
{
    public int Disc { get; init; } = 1;
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public long LengthMs { get; init; }
    public string RecordingId { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Composer { get; init; } = "";
}

public sealed class LookupException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Retrying other songs won't help (bad key, no internet): stop the whole lookup.</summary>
    public bool Fatal { get; init; }
}

public static class LookupText
{
    public static int Year(string date) =>
        date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), out var y) ? y : 0;

    /// <summary>Lower-case letters and digits only, for loose title comparison ("She's Hearing Voices" = "shes hearing voices").</summary>
    public static string Loose(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public static bool SameTitle(string? a, string? b) => Loose(a) == Loose(b);

    private static readonly HashSet<string> UpperWords = new(StringComparer.OrdinalIgnoreCase)
        { "uk", "us", "idm", "edm", "ebm", "dj", "r&b", "rnb", "nyc", "lofi", "j", "k", "c" };

    /// <summary>"dance-punk" → "Dance-Punk", "indie rock" → "Indie Rock", "uk garage" → "UK Garage", "r&amp;b" → "R&amp;B".</summary>
    public static string GenreName(string genre)
    {
        var sb = new System.Text.StringBuilder(genre.Length);
        var word = new System.Text.StringBuilder();
        void Flush()
        {
            if (word.Length == 0) return;
            var w = word.ToString();
            sb.Append(UpperWords.Contains(w) ? w.ToUpperInvariant()
                : w is "and" or "of" or "n" ? w
                : char.ToUpperInvariant(w[0]) + w[1..]);
            word.Clear();
        }
        foreach (var ch in genre.Trim())
        {
            if (ch is ' ' or '-' or '/') { Flush(); sb.Append(ch); }
            else word.Append(ch);
        }
        Flush();
        return sb.ToString();
    }
}
