namespace TorTunes.Core.Models;

/// <summary>One audio file in a library root (a "master").</summary>
public sealed class Track
{
    public long Id { get; set; }
    public long RootId { get; set; }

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
}
