namespace TorTunes.Core.Models;

/// <summary>One audio file in a library root (a "master").</summary>
public sealed class Track
{
    public long Id { get; set; }
    public long RootId { get; set; }

    /// <summary>Stable id ("t_…"), set once when the song enters the library and kept through rescans and tag edits.</summary>
    public string Uid { get; set; } = "";
    /// <summary>Stable id of the song's album ("al_…"); follows the album when it's renamed. See <see cref="Data.GroupIds"/>.</summary>
    public string AlbumUid { get; set; } = "";
    /// <summary>Stable id of the song's album artist ("ar_…").</summary>
    public string ArtistUid { get; set; } = "";

    /// <summary>Normalized absolute path (original casing).</summary>
    public string Path { get; set; } = "";

    /// <summary>Path relative to its library root, using '/' separators.</summary>
    public string RelPath { get; set; } = "";

    public long MtimeTicks { get; set; }
    public long Size { get; set; }
    public long DurationMs { get; set; }
    public AudioCodec Codec { get; set; }
    public int BitDepth { get; set; }
    public int SampleRate { get; set; }
    public int Bitrate { get; set; }

    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public int Year { get; set; }
    public string Genre { get; set; } = "";
    public int TrackNo { get; set; }
    public int TrackTotal { get; set; }
    public int DiscNo { get; set; }
    public int DiscTotal { get; set; }
    public string Composer { get; set; } = "";
    public string Comment { get; set; } = "";

    public string AudioHash { get; set; } = "";
    public string TagHash { get; set; } = "";
    public bool HasCover { get; set; }
    public string CoverHash { get; set; } = "";

    /// <summary>When the song came into the library (UTC ticks): the file's creation time when first seen, then kept.</summary>
    public long AddedTicks { get; set; }

    /// <summary>Album Artist, falling back to Artist (SPEC §4).</summary>
    public string GroupArtist => string.IsNullOrWhiteSpace(AlbumArtist) ? Artist : AlbumArtist;

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title;

    public Track Clone() => (Track)MemberwiseClone();

    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);

    public string FormatLabel => Codec switch
    {
        _ when Codec.IsLossless() && BitDepth > 0 && SampleRate > 0 =>
            $"{Codec.ToString().ToUpperInvariant()} {BitDepth}/{SampleRate / 1000.0:0.#}",
        _ when Bitrate > 0 => $"{Codec.ToString().ToUpperInvariant()} {Bitrate} kbps",
        _ => Codec.ToString().ToUpperInvariant(),
    };

    /// <summary>
    /// One quality line for a set of songs (an album): "FLAC 24/96" when they all match, "MP3 192–320 kbps" for one
    /// lossy codec at varying bitrates, up to two formats ("FLAC 16/44.1, FLAC 24/96"), else just the codecs.
    /// </summary>
    public static string QualitySummary(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        if (list.Count == 0) return "";
        var labels = list.Select(t => t.FormatLabel).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
        if (labels.Count == 1) return labels[0];
        var codecs = list.Select(t => t.Codec).Distinct().ToList();
        if (codecs.Count == 1 && codecs[0].IsLossy())
        {
            var rates = list.Where(t => t.Bitrate > 0).Select(t => t.Bitrate).ToList();
            var name = codecs[0].ToString().ToUpperInvariant();
            return rates.Count == 0 ? name : $"{name} {rates.Min()}–{rates.Max()} kbps";
        }
        if (labels.Count == 2 && codecs.All(c => c.IsLossless())) return string.Join(", ", labels);
        return string.Join(", ", codecs.Select(c => c.ToString().ToUpperInvariant()).OrderBy(c => c, StringComparer.Ordinal));
    }
}
