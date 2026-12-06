using System.Diagnostics;
using System.Text;
using TorTunes.Core.Audio;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

/// <summary>Runs ffmpeg for conversions and writes tags/art onto output files with TagLib (SPEC §7.3).</summary>
public sealed class Converter(string ffmpegPath)
{
    public string FfmpegPath { get; } = ffmpegPath;

    /// <summary>
    /// ffmpeg arguments: audio only, no metadata (the app writes tags afterwards), soxr resampling,
    /// triangular dither when reducing bit depth, FLAC output.
    /// </summary>
    public static string BuildArgs(string input, string output, FileDecision d)
    {
        var sampleFmt = d.OutBitDepth <= 16 ? "s16" : "s32";
        var sb = new StringBuilder();
        sb.Append("-hide_banner -nostdin -loglevel error -y ");
        sb.Append($"-i \"{input}\" ");
        sb.Append("-map 0:a:0 -vn -sn -dn -map_metadata -1 -map_chapters -1 ");
        sb.Append($"-af \"aresample=resampler=soxr:precision=28:dither_method=triangular:osr={d.OutSampleRate}\" ");
        sb.Append($"-sample_fmt {sampleFmt} ");
        if (d.OutBitDepth > 16) sb.Append($"-bits_per_raw_sample {d.OutBitDepth} ");
        sb.Append("-c:a flac -compression_level 5 ");
        sb.Append($"\"{output}\"");
        return sb.ToString();
    }

    public async Task ConvertAsync(string input, string output, FileDecision d, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(FfmpegPath, BuildArgs(input, output, d))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        try
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal; // keep playback and the UI smooth
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // already finished (a Mac says "No such process")
        var stderr = p.StandardError.ReadToEndAsync(ct);
        _ = p.StandardOutput.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed: {(await stderr).Trim()}");
    }

    /// <summary>
    /// Copies every tag field and the cover from the master onto <paramref name="outPath"/> (never the master),
    /// resizing the cover if the preset says so.
    /// </summary>
    public static void WriteTagsFromMaster(string masterPath, string outPath, CoverMode cover, int coverMaxPx)
    {
        using var src = TagLib.File.Create(new TagReader.ReadOnlyFileAbstraction(masterPath), TagLib.ReadStyle.None);
        using var dst = TagLib.File.Create(outPath);
        var s = src.Tag;
        var d = dst.Tag;
        d.Title = s.Title;
        d.Performers = s.Performers ?? [];
        d.AlbumArtists = s.AlbumArtists ?? [];
        d.Album = s.Album;
        d.Year = s.Year;
        d.Genres = s.Genres ?? [];
        d.Track = s.Track;
        d.TrackCount = s.TrackCount;
        d.Disc = s.Disc;
        d.DiscCount = s.DiscCount;
        d.Composers = s.Composers ?? [];
        d.Comment = s.Comment;
        d.Lyrics = s.Lyrics;
        d.Conductor = s.Conductor;
        d.Grouping = s.Grouping;
        d.BeatsPerMinute = s.BeatsPerMinute;
        d.Copyright = s.Copyright;
        d.Publisher = s.Publisher;
        d.ISRC = s.ISRC;
        d.TitleSort = s.TitleSort;
        d.AlbumSort = s.AlbumSort;
        d.PerformersSort = s.PerformersSort ?? [];
        d.AlbumArtistsSort = s.AlbumArtistsSort ?? [];
        d.ComposersSort = s.ComposersSort ?? [];
        d.ReplayGainTrackGain = s.ReplayGainTrackGain;
        d.ReplayGainTrackPeak = s.ReplayGainTrackPeak;
        d.ReplayGainAlbumGain = s.ReplayGainAlbumGain;
        d.ReplayGainAlbumPeak = s.ReplayGainAlbumPeak;
        if (!string.IsNullOrEmpty(s.MusicBrainzTrackId)) d.MusicBrainzTrackId = s.MusicBrainzTrackId;
        if (!string.IsNullOrEmpty(s.MusicBrainzReleaseId)) d.MusicBrainzReleaseId = s.MusicBrainzReleaseId;
        if (!string.IsNullOrEmpty(s.MusicBrainzArtistId)) d.MusicBrainzArtistId = s.MusicBrainzArtistId; // TagLib throws on null here
        if (!string.IsNullOrEmpty(s.MusicBrainzReleaseArtistId)) d.MusicBrainzReleaseArtistId = s.MusicBrainzReleaseArtistId;
        d.Pictures = CoverPictures(s.Pictures, cover, coverMaxPx);
        dst.Save();
    }

    /// <summary>Replaces only the art on an output file (used for copies with "resize cover").</summary>
    public static void ResizeCover(string outPath, int maxPx)
    {
        using var f = TagLib.File.Create(outPath);
        if (f.Tag.Pictures is not { Length: > 0 } pics) return;
        f.Tag.Pictures = CoverPictures(pics, CoverMode.Resize, maxPx);
        f.Save();
    }

    private static TagLib.IPicture[] CoverPictures(TagLib.IPicture[]? pictures, CoverMode cover, int maxPx)
    {
        if (pictures is not { Length: > 0 }) return [];
        if (cover == CoverMode.KeepAsIs)
            return pictures.Select(p => (TagLib.IPicture)new TagLib.Picture(p.Data) { Type = p.Type, MimeType = p.MimeType, Description = p.Description }).ToArray();
        var front = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures[0];
        try
        {
            var jpg = ImageTools.FitJpeg(front.Data.Data, maxPx, 90);
            return [new TagLib.Picture(new TagLib.ByteVector(jpg)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg", Description = "" }];
        }
        catch (Exception)
        {
            return [new TagLib.Picture(front.Data) { Type = TagLib.PictureType.FrontCover, MimeType = front.MimeType }];
        }
    }
}
