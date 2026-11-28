namespace TorTunes.Core.Tags;

/// <summary>
/// A set of edits to apply to one or many files. A null field means "leave as it is" (e.g. a field that showed
/// "Multiple values" and wasn't touched). An empty string or 0 clears the field.
/// </summary>
public sealed class TagChanges
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Album { get; set; }
    public int? Year { get; set; }
    public string? Genre { get; set; }
    public int? TrackNo { get; set; }
    public int? TrackTotal { get; set; }
    public int? DiscNo { get; set; }
    public int? DiscTotal { get; set; }
    public string? Composer { get; set; }
    public string? Comment { get; set; }

    /// <summary>Record label (shown as "Publisher").</summary>
    public string? Publisher { get; set; }

    // MusicBrainz identifiers, written by the online lookup so later lookups (and other apps) can find the exact release.
    public string? MusicBrainzReleaseId { get; set; }
    public string? MusicBrainzReleaseGroupId { get; set; }
    public string? MusicBrainzTrackId { get; set; }
    public string? MusicBrainzArtistId { get; set; }
    public string? MusicBrainzReleaseArtistId { get; set; }

    /// <summary>New front cover (already resized if wanted). Replaces existing art.</summary>
    public byte[]? Cover { get; set; }

    /// <summary>Remove all embedded art.</summary>
    public bool RemoveCover { get; set; }

    public TagChanges Clone() => (TagChanges)MemberwiseClone();

    public bool IsEmpty =>
        Title == null && Artist == null && AlbumArtist == null && Album == null && Year == null && Genre == null &&
        TrackNo == null && TrackTotal == null && DiscNo == null && DiscTotal == null && Composer == null &&
        Comment == null && Publisher == null && MusicBrainzReleaseId == null && MusicBrainzReleaseGroupId == null &&
        MusicBrainzTrackId == null && MusicBrainzArtistId == null && MusicBrainzReleaseArtistId == null && Cover == null && !RemoveCover;
}
