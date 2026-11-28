using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace TorTunes.Core.Lookup;

/// <summary>
/// MusicBrainz (track info) and Cover Art Archive (covers). Both are free and need no account.
/// MusicBrainz allows about one request per second per app, so requests are spaced out and retried
/// when the server says it's busy.
/// </summary>
public sealed class MusicBrainzClient : IDisposable
{
    private const string Api = "https://musicbrainz.org/ws/2/";
    private const string CoverApi = "https://coverartarchive.org/";
    private const string Inc = "recordings+artist-credits+labels+genres+release-groups+recording-level-rels+work-rels+work-level-rels+artist-rels";

    private readonly HttpClient _http;
    private readonly Throttle _throttle = new(TimeSpan.FromMilliseconds(1100));

    public MusicBrainzClient(HttpMessageHandler? handler = null)
    {
        _http = handler != null ? new HttpClient(handler) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public static string UserAgent =>
        $"TorTunes/{typeof(MusicBrainzClient).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"} ( personal music library app )";

    /// <summary>Searches releases by album title and artist, best matches first.</summary>
    public async Task<List<ReleaseCandidate>> SearchReleasesAsync(string artist, string album, int trackCount = 0, CancellationToken ct = default)
    {
        var query = BuildQuery(artist, album, trackCount);
        if (query.Length == 0) return [];
        var json = await GetJsonAsync($"{Api}release/?query={Uri.EscapeDataString(query)}&limit=25&fmt=json", ct);
        return MusicBrainzParser.ParseSearch(json);
    }

    /// <summary>Lucene query for the release search; quotes and special characters are escaped.</summary>
    public static string BuildQuery(string artist, string album, int trackCount = 0)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(album)) parts.Add($"release:\"{Escape(album)}\"");
        if (!string.IsNullOrWhiteSpace(artist)) parts.Add($"artist:\"{Escape(artist)}\"");
        if (parts.Count == 0) return "";
        if (trackCount > 0) parts.Add($"tracks:{trackCount}");
        return string.Join(" AND ", parts);
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Trim())
        {
            if (ch is '"' or '\\') sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public async Task<ReleaseDetail> GetReleaseAsync(string releaseId, CancellationToken ct = default)
    {
        var json = await GetJsonAsync($"{Api}release/{Uri.EscapeDataString(releaseId)}?inc={Inc}&fmt=json", ct);
        return MusicBrainzParser.ParseRelease(json);
    }

    /// <summary>
    /// Front cover from the Cover Art Archive. <paramref name="size"/> is 250, 500 or 1200 (thumbnails), or 0 for the
    /// original upload. Falls back to the release group's cover. Returns null when there's no cover.
    /// </summary>
    public async Task<byte[]?> GetFrontCoverAsync(string releaseId, string? releaseGroupId, int size = 500, CancellationToken ct = default)
    {
        var suffix = size > 0 ? $"front-{size}" : "front";
        foreach (var url in new[]
                 {
                     $"{CoverApi}release/{releaseId}/{suffix}",
                     string.IsNullOrEmpty(releaseGroupId) ? null : $"{CoverApi}release-group/{releaseGroupId}/{suffix}",
                 })
        {
            if (url == null) continue;
            using var res = await _http.GetAsync(url, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) continue;
            if (!res.IsSuccessStatusCode) throw new LookupException($"The Cover Art Archive answered {(int)res.StatusCode} {res.ReasonPhrase}.");
            return await res.Content.ReadAsByteArrayAsync(ct);
        }
        return null;
    }

    private async Task<string> GetJsonAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            await _throttle.WaitAsync(ct);
            HttpResponseMessage res;
            try
            {
                res = await _http.GetAsync(url, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new LookupException("Couldn't reach MusicBrainz. Check your internet connection.", ex);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new LookupException("MusicBrainz didn't answer in time. Try again in a moment.", ex);
            }
            using (res)
            {
                // 503 = rate limited / busy: wait a little and try again.
                if (res.StatusCode == HttpStatusCode.ServiceUnavailable && attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 1.5), ct);
                    continue;
                }
                if (res.StatusCode == HttpStatusCode.NotFound) throw new LookupException("MusicBrainz doesn't know that release.");
                if (!res.IsSuccessStatusCode)
                    throw new LookupException(res.StatusCode == HttpStatusCode.ServiceUnavailable
                        ? "MusicBrainz is busy right now. Try again in a minute."
                        : $"MusicBrainz answered {(int)res.StatusCode} {res.ReasonPhrase}.");
                return await res.Content.ReadAsStringAsync(ct);
            }
        }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Spaces requests at least <c>interval</c> apart, across threads.</summary>
internal sealed class Throttle(TimeSpan interval)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    public async Task WaitAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var wait = _next - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _next = DateTime.UtcNow + interval;
        }
        finally
        {
            _gate.Release();
        }
    }
}
