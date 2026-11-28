namespace TorTunes.Core.Models;

public enum AudioCodec
{
    Unknown = 0,
    Flac,
    Alac,
    Aac,
    Mp3,
    Wav,
    Aiff,
    Vorbis,
    Opus,
}

public static class AudioCodecExtensions
{
    public static bool IsLossless(this AudioCodec c) =>
        c is AudioCodec.Flac or AudioCodec.Alac or AudioCodec.Wav or AudioCodec.Aiff;

    public static bool IsLossy(this AudioCodec c) =>
        c is AudioCodec.Mp3 or AudioCodec.Aac or AudioCodec.Vorbis or AudioCodec.Opus;
}
