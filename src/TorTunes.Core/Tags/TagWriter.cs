using TorTunes.Core.Audio;

namespace TorTunes.Core.Tags;

/// <summary>Everything editable in one file's tags, captured before an edit so it can be undone.</summary>
public sealed record TagSnapshot(
    string Path,
    string? Title, string[] Performers, string[] AlbumArtists, string? Album, uint Year, string[] Genres,
    uint Track, uint TrackCount, uint Disc, uint DiscCount, string[] Composers, string? Comment,
    IReadOnlyList<(byte[] Data, string Mime, TagLib.PictureType Type, string Description)> Pictures);

/// <summary>
/// Writes tags to master files. This is the only code in TorTunes allowed to modify a master (SPEC §6),
/// and it does so atomically: tags are written to a copy next to the file, which then replaces the original.
/// </summary>
public static class TagWriter
{
    public static TagSnapshot Snapshot(string path)
    {
        using var f = TagLib.File.Create(new TagReader.ReadOnlyFileAbstraction(path));
        var t = f.Tag;
        return new TagSnapshot(path, t.Title, t.Performers ?? [], t.AlbumArtists ?? [], t.Album, t.Year, t.Genres ?? [],
            t.Track, t.TrackCount, t.Disc, t.DiscCount, t.Composers ?? [], t.Comment,
            (t.Pictures ?? []).Select(p => (p.Data.Data, p.MimeType ?? "image/jpeg", p.Type, p.Description ?? "")).ToList());
    }

    public static void Apply(string path, TagChanges c) => WriteAtomically(path, tag =>
    {
        if (c.Title != null) tag.Title = NullIfEmpty(c.Title);
        if (c.Artist != null) tag.Performers = Many(c.Artist);
        if (c.AlbumArtist != null) tag.AlbumArtists = Many(c.AlbumArtist);
        if (c.Album != null) tag.Album = NullIfEmpty(c.Album);
        if (c.Year != null) tag.Year = (uint)Math.Max(0, c.Year.Value);
        if (c.Genre != null) tag.Genres = Many(c.Genre);
        if (c.TrackNo != null) tag.Track = (uint)Math.Max(0, c.TrackNo.Value);
        if (c.TrackTotal != null) tag.TrackCount = (uint)Math.Max(0, c.TrackTotal.Value);
        if (c.DiscNo != null) tag.Disc = (uint)Math.Max(0, c.DiscNo.Value);
        if (c.DiscTotal != null) tag.DiscCount = (uint)Math.Max(0, c.DiscTotal.Value);
        if (c.Composer != null) tag.Composers = Many(c.Composer);
        if (c.Comment != null) tag.Comment = NullIfEmpty(c.Comment);
        if (c.RemoveCover) tag.Pictures = [];
        if (c.Cover != null)
        {
            tag.Pictures =
            [
                new TagLib.Picture(new TagLib.ByteVector(c.Cover))
                {
                    Type = TagLib.PictureType.FrontCover,
                    MimeType = ImageTools.MimeType(c.Cover),
                    Description = "",
                },
            ];
        }
    });

    public static void Restore(TagSnapshot s) => WriteAtomically(s.Path, tag =>
    {
        tag.Title = s.Title;
        tag.Performers = s.Performers;
        tag.AlbumArtists = s.AlbumArtists;
        tag.Album = s.Album;
        tag.Year = s.Year;
        tag.Genres = s.Genres;
        tag.Track = s.Track;
        tag.TrackCount = s.TrackCount;
        tag.Disc = s.Disc;
        tag.DiscCount = s.DiscCount;
        tag.Composers = s.Composers;
        tag.Comment = s.Comment;
        tag.Pictures = s.Pictures
            .Select(p => (TagLib.IPicture)new TagLib.Picture(new TagLib.ByteVector(p.Data)) { MimeType = p.Mime, Type = p.Type, Description = p.Description })
            .ToArray();
    });

    /// <summary>Copies the file, edits the copy, then swaps it in with File.Replace so the master is never half-written.</summary>
    private static void WriteAtomically(string path, Action<TagLib.Tag> edit)
    {
        var dir = Path.GetDirectoryName(path)!;
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.tortunes-{Guid.NewGuid():N}.tmp{Path.GetExtension(path)}");
        try
        {
            File.Copy(path, tmp);
            File.SetAttributes(tmp, FileAttributes.Normal);
            using (var f = TagLib.File.Create(tmp, MimeFor(path), TagLib.ReadStyle.Average))
            {
                edit(f.Tag);
                f.Save();
            }
            File.Replace(tmp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>TagLib picks the format from the extension; the temp name keeps it but we pass the mime type to be safe.</summary>
    private static string MimeFor(string path) => "taglib/" + Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Multi-artist fields are written as a single value, matching how they're shown and edited.</summary>
    private static string[] Many(string s) => string.IsNullOrWhiteSpace(s) ? [] : [s.Trim()];
}
