using System.Diagnostics;
using System.Text.Json;
using TorTunes.Core.Audio;
using static TorTunes.Core.Lookup.MusicBrainzParser;

namespace TorTunes.Core.Lookup;

/// <summary>
/// Acoustic fingerprints (Chromaprint), made with ffmpeg's chromaprint output, which produces the same
/// fingerprint as AcoustID's own fpcalc tool: the first 120 seconds of audio, algorithm 2 (the default).
/// </summary>
public static class Fingerprinter
{
    public static async Task<string> ComputeAsync(string path, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Require())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-v", "error", "-i", path, "-t", "120", "-vn", "-ac", "2",
                     "-f", "chromaprint", "-algorithm", "1", "-fp_format", "base64", "-" })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new LookupException("Couldn't start ffmpeg.");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { /* already gone */ } });
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        var fp = (await stdout).Trim();
        if (p.ExitCode != 0 || fp.Length == 0)
            throw new LookupException($"Couldn't fingerprint {Path.GetFileName(path)}: {(await stderr).Trim()}");
        return fp;
    }
}

/// <summary>A release that one fingerprinted file was found on, and where on it.</summary>
public sealed record AcoustIdRelease(
    string ReleaseId, string Title, string Artist, string Country, string Date, int TrackCount, string Format, int Disc, int Position);

/// <summary>One recording AcoustID thinks a file is.</summary>
public sealed record AcoustIdMatch(double Score, string RecordingId, string Title, string Artist, IReadOnlyList<AcoustIdRelease> Releases);

/// <summary>
/// AcoustID identifies songs by how they sound. It needs a free application key from acoustid.org.
/// The service allows three requests per second.
/// </summary>
public sealed class AcoustIdClient : IDisposable
{
    private const string Api = "https://api.acoustid.org/v2/lookup";
    private readonly HttpClient _http;
    private readonly Throttle _throttle = new(TimeSpan.FromMilliseconds(350));
    private readonly string _key;

    public AcoustIdClient(string apiKey, HttpMessageHandler? handler = null)
    {
        _key = apiKey.Trim();
        _http = handler != null ? new HttpClient(handler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(MusicBrainzClient.UserAgent);
    }

    public async Task<List<AcoustIdMatch>> LookupAsync(string fingerprint, int durationSeconds, CancellationToken ct = default)
    {
        await _throttle.WaitAsync(ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client"] = _key,
            ["format"] = "json",
            ["meta"] = "recordings releases tracks",
            ["duration"] = Math.Max(1, durationSeconds).ToString(),
            ["fingerprint"] = fingerprint,
        });
        string json;
        try
        {
            using var res = await _http.PostAsync(Api, form, ct);
            json = await res.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new LookupException("Couldn't reach AcoustID. Check your internet connection.", ex) { Fatal = true };
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new LookupException("AcoustID didn't answer in time. Try again in a moment.", ex);
        }
        return AcoustIdParser.Parse(json);
    }

    public void Dispose() => _http.Dispose();
}

public static class AcoustIdParser
{
    public static List<AcoustIdMatch> Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new LookupException("AcoustID sent an answer TorTunes couldn't read.", ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (Str(root, "status") != "ok")
            {
                var err = root.TryGetProperty("error", out var e) ? e : default;
                var code = Int(err, "code");
                var message = Str(err, "message");
                throw new LookupException(code == 4 // invalid API key
                    ? "AcoustID didn't accept the API key. Check it in Settings → Online lookup."
                    : $"AcoustID error: {(message.Length > 0 ? message : "unknown")}.") { Fatal = code == 4 };
            }

            var matches = new List<AcoustIdMatch>();
            foreach (var result in Arr(root, "results"))
            {
                var score = Dbl(result, "score");
                foreach (var rec in Arr(result, "recordings"))
                {
                    var recArtist = Artists(rec);
                    var releases = new List<AcoustIdRelease>();
                    foreach (var rel in Arr(rec, "releases"))
                    {
                        var relArtist = Artists(rel);
                        foreach (var medium in Arr(rel, "mediums"))
                        {
                            var disc = Int(medium, "position");
                            foreach (var t in Arr(medium, "tracks"))
                            {
                                releases.Add(new AcoustIdRelease(
                                    Str(rel, "id"), Str(rel, "title"), relArtist.Length > 0 ? relArtist : recArtist,
                                    Str(rel, "country"), DateText(rel), Int(rel, "track_count"), Str(medium, "format"),
                                    disc > 0 ? disc : 1, Int(t, "position")));
                            }
                        }
                    }
                    matches.Add(new AcoustIdMatch(score, Str(rec, "id"), Str(rec, "title"), recArtist, releases));
                }
            }
            return matches;
        }
    }

    private static string Artists(JsonElement e)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in Arr(e, "artists")) sb.Append(Str(a, "name")).Append(Str(a, "joinphrase"));
        return sb.ToString().Trim();
    }

    private static string DateText(JsonElement rel)
    {
        if (!rel.TryGetProperty("date", out var d) || d.ValueKind != JsonValueKind.Object) return "";
        var y = Int(d, "year");
        if (y == 0) return "";
        var m = Int(d, "month");
        var day = Int(d, "day");
        return m == 0 ? $"{y:0000}" : day == 0 ? $"{y:0000}-{m:00}" : $"{y:0000}-{m:00}-{day:00}";
    }

    /// <summary>
    /// Turns per-file matches into album candidates: releases that the most files were found on come first,
    /// then those whose track count is closest to the number of files.
    /// </summary>
    public static List<ReleaseCandidate> Aggregate(IReadOnlyList<IReadOnlyList<AcoustIdMatch>> perFile, double minScore = 0.5)
    {
        var byRelease = new Dictionary<string, (AcoustIdRelease Info, HashSet<int> Files, double Score)>();
        for (int i = 0; i < perFile.Count; i++)
        {
            foreach (var m in perFile[i].Where(m => m.Score >= minScore))
            {
                foreach (var r in m.Releases.DistinctBy(r => r.ReleaseId))
                {
                    if (!byRelease.TryGetValue(r.ReleaseId, out var entry))
                        entry = (r, [], 0);
                    if (entry.Files.Add(i)) entry.Score += m.Score;
                    byRelease[r.ReleaseId] = entry;
                }
            }
        }
        int files = perFile.Count;
        return byRelease.Values
            .OrderByDescending(e => e.Files.Count)
            .ThenBy(e => Math.Abs(e.Info.TrackCount - files))
            .ThenByDescending(e => e.Score)
            .ThenBy(e => string.IsNullOrEmpty(e.Info.Date) ? "9999" : e.Info.Date, StringComparer.Ordinal)
            .Take(25)
            .Select(e => new ReleaseCandidate
            {
                Id = e.Info.ReleaseId,
                Title = e.Info.Title,
                ArtistCredit = e.Info.Artist,
                Country = e.Info.Country,
                Date = e.Info.Date,
                TrackCount = e.Info.TrackCount,
                Format = e.Info.Format,
                Source = LookupSource.AcoustId,
                FilesMatched = e.Files.Count,
                Score = e.Files.Count,
            })
            .ToList();
    }

    /// <summary>For each file, the recording IDs AcoustID matched it to (used to line files up with tracks).</summary>
    public static List<HashSet<string>> RecordingIds(IReadOnlyList<IReadOnlyList<AcoustIdMatch>> perFile, double minScore = 0.5) =>
        perFile.Select(ms => ms.Where(m => m.Score >= minScore && m.RecordingId.Length > 0).Select(m => m.RecordingId).ToHashSet()).ToList();
}
