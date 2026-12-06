using System.IO.Hashing;
using System.Text;
using TorTunes.Core.Models;

namespace TorTunes.Core.Audio;

public static class TagReader
{
    public static readonly IReadOnlySet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".m4a", ".mp4", ".aac", ".alac", ".mp3", ".wav", ".aif", ".aiff", ".aifc", ".ogg", ".oga", ".opus",
    };

    public static bool IsSupported(string path)
    {
        if (!SupportedExtensions.Contains(Path.GetExtension(path))) return false;
        var name = Path.GetFileName(path);
        if (name.StartsWith("._", StringComparison.Ordinal)) return false; // macOS resource-fork files, not audio
        if (name.StartsWith('.') && name.Contains(".tortunes-", StringComparison.Ordinal)) return false; // our own temp files
        return !InSystemFolder(path);
    }

    /// <summary>Folders macOS and Windows keep for themselves on a disk (Spotlight index, trash, recycle bin…).</summary>
    private static readonly HashSet<string> SystemFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tortunes", ".Spotlight-V100", ".fseventsd", ".Trashes", ".TemporaryItems", ".DocumentRevisions-V100", "$RECYCLE.BIN", "System Volume Information",
    };

    private static bool InSystemFolder(string path) =>
        path.Split('\\', '/').SkipLast(1).Any(SystemFolders.Contains);

    /// <summary>Reads file info, tags and hashes into a new <see cref="Track"/> (Id/RootId/RelPath not set).</summary>
    /// <param name="hashAudio">
    /// Also compute <see cref="Track.AudioHash"/>, which reads the whole file. Import skips it while scanning (so the
    /// scan is quick) and hashes in the background afterwards.
    /// </param>
    public static Track Read(string path, bool hashAudio = true)
    {
        var fi = new FileInfo(path);
        var t = new Track
        {
            Path = PathUtil.Normalize(path),
            MtimeTicks = fi.LastWriteTimeUtc.Ticks,
            Size = fi.Length,
        };

        using (var f = TagLib.File.Create(new ReadOnlyFileAbstraction(path), TagLib.ReadStyle.Average))
        {
            var p = f.Properties;
            if (p != null)
            {
                t.DurationMs = (long)p.Duration.TotalMilliseconds;
                t.SampleRate = p.AudioSampleRate;
                t.BitDepth = p.BitsPerSample;
                t.Bitrate = p.AudioBitrate;
            }
            t.Codec = DetectCodec(path, f);
            if (!t.Codec.IsLossless()) t.BitDepth = 0;

            var tag = f.Tag;
            t.Title = tag.Title ?? "";
            t.Artist = tag.JoinedPerformers ?? "";
            t.AlbumArtist = tag.JoinedAlbumArtists ?? "";
            t.Album = tag.Album ?? "";
            t.Year = (int)tag.Year;
            t.Genre = tag.JoinedGenres ?? "";
            t.TrackNo = (int)tag.Track;
            t.TrackTotal = (int)tag.TrackCount;
            t.DiscNo = (int)tag.Disc;
            t.DiscTotal = (int)tag.DiscCount;
            t.Composer = tag.JoinedComposers ?? "";
            t.Comment = tag.Comment ?? "";

            var pic = tag.Pictures?.FirstOrDefault(x => x.Type == TagLib.PictureType.FrontCover) ?? tag.Pictures?.FirstOrDefault();
            if (pic != null && pic.Data.Count > 0)
            {
                t.HasCover = true;
                t.CoverHash = Convert.ToHexStringLower(XxHash128.Hash(pic.Data.Data));
            }
        }

        t.TagHash = ComputeTagHash(t);
        if (hashAudio) t.AudioHash = AudioHasher.Compute(path);
        return t;
    }

    /// <summary>Reads only the front cover bytes (or null).</summary>
    public static byte[]? ReadCover(string path)
    {
        using var f = TagLib.File.Create(new ReadOnlyFileAbstraction(path), TagLib.ReadStyle.None);
        var pic = f.Tag.Pictures?.FirstOrDefault(x => x.Type == TagLib.PictureType.FrontCover) ?? f.Tag.Pictures?.FirstOrDefault();
        return pic is { Data.Count: > 0 } ? pic.Data.Data : null;
    }

    /// <summary>Tags the library doesn't keep in its database, read on demand (by the online lookup).</summary>
    public sealed record Extras(string Publisher, string MusicBrainzReleaseId, string MusicBrainzTrackId);

    public static Extras ReadExtras(string path)
    {
        using var f = TagLib.File.Create(new ReadOnlyFileAbstraction(path), TagLib.ReadStyle.None);
        var t = Tags.TagWriter.ExtendedTag(f);
        return new Extras(t.Publisher ?? "", t.MusicBrainzReleaseId ?? "", t.MusicBrainzTrackId ?? "");
    }

    /// <summary>Hash of all editable tag fields plus the cover. Changes when tags or art change.</summary>
    public static string ComputeTagHash(Track t)
    {
        var sb = new StringBuilder();
        foreach (var v in new object[]
                 {
                     t.Title, t.Artist, t.AlbumArtist, t.Album, t.Year, t.Genre, t.TrackNo, t.TrackTotal,
                     t.DiscNo, t.DiscTotal, t.Composer, t.Comment, t.CoverHash,
                 })
            sb.Append(v).Append('\u001f');
        return Convert.ToHexStringLower(XxHash128.Hash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static AudioCodec DetectCodec(string path, TagLib.File f)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var desc = string.Join(" ", f.Properties?.Codecs.Where(c => c != null).Select(c => c.Description ?? "") ?? []).ToLowerInvariant();
        switch (ext)
        {
            case ".flac": return AudioCodec.Flac;
            case ".mp3": return AudioCodec.Mp3;
            case ".wav": return AudioCodec.Wav;
            case ".aif" or ".aiff" or ".aifc": return AudioCodec.Aiff;
            case ".opus": return AudioCodec.Opus;
            case ".m4a" or ".mp4" or ".alac" or ".aac":
                return desc.Contains("alac") || desc.Contains("lossless") ? AudioCodec.Alac : AudioCodec.Aac;
            case ".ogg" or ".oga":
                if (desc.Contains("opus")) return AudioCodec.Opus;
                if (desc.Contains("flac")) return AudioCodec.Flac;
                return AudioCodec.Vorbis;
            default: return AudioCodec.Unknown;
        }
    }

    /// <summary>Opens files read-only and shareable so reading never locks or modifies a master.</summary>
    public sealed class ReadOnlyFileAbstraction(string path) : TagLib.File.IFileAbstraction
    {
        public string Name => path;
        public Stream ReadStream => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        public Stream WriteStream => throw new InvalidOperationException("Read-only access.");
        public void CloseStream(Stream stream) => stream.Dispose();
    }
}
