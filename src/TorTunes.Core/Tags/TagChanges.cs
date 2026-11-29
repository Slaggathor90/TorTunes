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

    /// <summary>These changes with <paramref name="over"/> laid on top: every field <paramref name="over"/> sets wins.</summary>
    public TagChanges MergedWith(TagChanges over)
    {
        var c = Clone();
        c.Title = over.Title ?? Title;
        c.Artist = over.Artist ?? Artist;
        c.AlbumArtist = over.AlbumArtist ?? AlbumArtist;
        c.Album = over.Album ?? Album;
        c.Year = over.Year ?? Year;
        c.Genre = over.Genre ?? Genre;
        c.TrackNo = over.TrackNo ?? TrackNo;
        c.TrackTotal = over.TrackTotal ?? TrackTotal;
        c.DiscNo = over.DiscNo ?? DiscNo;
        c.DiscTotal = over.DiscTotal ?? DiscTotal;
        c.Composer = over.Composer ?? Composer;
        c.Comment = over.Comment ?? Comment;
        c.Publisher = over.Publisher ?? Publisher;
        c.MusicBrainzReleaseId = over.MusicBrainzReleaseId ?? MusicBrainzReleaseId;
        c.MusicBrainzReleaseGroupId = over.MusicBrainzReleaseGroupId ?? MusicBrainzReleaseGroupId;
        c.MusicBrainzTrackId = over.MusicBrainzTrackId ?? MusicBrainzTrackId;
        c.MusicBrainzArtistId = over.MusicBrainzArtistId ?? MusicBrainzArtistId;
        c.MusicBrainzReleaseArtistId = over.MusicBrainzReleaseArtistId ?? MusicBrainzReleaseArtistId;
        if (over.Cover != null) { c.Cover = over.Cover; c.RemoveCover = false; }
        else if (over.RemoveCover) { c.Cover = null; c.RemoveCover = true; }
        return c;
    }

    /// <summary>A copy of the song as it will look once these changes are written (for naming files before writing).</summary>
    public Models.Track ApplyTo(Models.Track t)
    {
        var c = t.Clone();
        if (Title != null) c.Title = Title;
        if (Artist != null) c.Artist = Artist;
        if (AlbumArtist != null) c.AlbumArtist = AlbumArtist;
        if (Album != null) c.Album = Album;
        if (Year != null) c.Year = Math.Max(0, Year.Value);
        if (Genre != null) c.Genre = Genre;
        if (TrackNo != null) c.TrackNo = Math.Max(0, TrackNo.Value);
        if (TrackTotal != null) c.TrackTotal = Math.Max(0, TrackTotal.Value);
        if (DiscNo != null) c.DiscNo = Math.Max(0, DiscNo.Value);
        if (DiscTotal != null) c.DiscTotal = Math.Max(0, DiscTotal.Value);
        if (Composer != null) c.Composer = Composer;
        if (Comment != null) c.Comment = Comment;
        if (Cover != null) c.HasCover = true;
        else if (RemoveCover) c.HasCover = false;
        return c;
    }

    public bool IsEmpty =>
        Title == null && Artist == null && AlbumArtist == null && Album == null && Year == null && Genre == null &&
        TrackNo == null && TrackTotal == null && DiscNo == null && DiscTotal == null && Composer == null &&
        Comment == null && Publisher == null && MusicBrainzReleaseId == null && MusicBrainzReleaseGroupId == null &&
        MusicBrainzTrackId == null && MusicBrainzArtistId == null && MusicBrainzReleaseArtistId == null && Cover == null && !RemoveCover;
}
