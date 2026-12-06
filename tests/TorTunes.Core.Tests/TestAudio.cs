using System.Diagnostics;
using TorTunes.Core.Audio;

namespace TorTunes.Core.Tests;

/// <summary>Generates small real audio files with ffmpeg for tests.</summary>
public static class TestAudio
{
    public static string Ffmpeg => FfmpegLocator.Require();

    /// <param name="ext">flac, mp3, m4a (aac), alac, wav, aiff, ogg, opus</param>
    public static string Make(string path, string ext, int sampleRate = 44100, int bits = 16, double freq = 440, double seconds = 1.0,
        string? title = null, string? artist = null, string? album = null, int track = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var codec = ext switch
        {
            "flac" => $"-c:a flac -sample_fmt {(bits > 16 ? "s32" : "s16")} -bits_per_raw_sample {bits}",
            "mp3" => "-c:a libmp3lame -b:a 128k",
            "m4a" => "-c:a aac -b:a 128k",
            "alac" => $"-c:a alac -sample_fmt {(bits > 16 ? "s32p" : "s16p")}",
            "wav" => $"-c:a {(bits > 16 ? "pcm_s24le" : "pcm_s16le")}",
            "aiff" => $"-c:a {(bits > 16 ? "pcm_s24be" : "pcm_s16be")}",
            "ogg" => "-c:a libvorbis -q:a 3",
            "opus" => "-c:a libopus -b:a 96k",
            _ => throw new ArgumentException(ext),
        };
        var meta = "";
        if (title != null) meta += $" -metadata title=\"{title}\"";
        if (artist != null) meta += $" -metadata artist=\"{artist}\"";
        if (album != null) meta += $" -metadata album=\"{album}\"";
        if (track > 0) meta += $" -metadata track={track}";
        var ar = ext == "opus" ? 48000 : sampleRate;
        Run(Ffmpeg, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"-hide_banner -loglevel error -y -f lavfi -i \"sine=frequency={freq}:duration={seconds}:sample_rate={ar}\" -ac 2 {codec}{meta} \"{path}\""));
        return path;
    }

    public static string Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} failed: {err}");
        return stdout.Result;
    }

    public static void SetTags(string path, Action<TagLib.Tag> edit, byte[]? cover = null)
    {
        using var f = TagLib.File.Create(path);
        edit(f.Tag);
        if (cover != null)
            f.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/png" }];
        f.Save();
    }

    /// <summary>A tiny valid PNG of the given size filled with one colour, made with ffmpeg.</summary>
    public static byte[] MakePng(string dir, int size = 64, string color = "red")
    {
        var p = Path.Combine(dir, $"cover_{color}_{size}.png");
        if (!File.Exists(p))
            Run(Ffmpeg, $"-hide_banner -loglevel error -y -f lavfi -i color=c={color}:s={size}x{size} -frames:v 1 \"{p}\"");
        return File.ReadAllBytes(p);
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tortunes-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Sub(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { /* best effort */ }
    }
}

/// <summary>Tests written with Windows paths (C:\Music\a.flac) also run on a Mac: there the path becomes /C/Music/a.flac.</summary>
public static class TestPaths
{
    public static string Win(string path) =>
        OperatingSystem.IsWindows() ? path : "/" + path.Replace(":", "").Replace('\\', '/');
}

/// <summary>Some text follows the computer's number format (a Norwegian Mac shows 44,1). Tests that compare it run with fixed one.</summary>
public static class TestCulture
{
    public static void Invariant(Action test)
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { test(); }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }
}
