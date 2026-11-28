using System.Text.Json;

namespace TorTunes.Core.Lookup;

/// <summary>Turns MusicBrainz web service JSON (ws/2, fmt=json) into lookup models.</summary>
public static class MusicBrainzParser
{
    public static List<ReleaseCandidate> ParseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<ReleaseCandidate>();
        if (!doc.RootElement.TryGetProperty("releases", out var releases)) return list;
        foreach (var r in releases.EnumerateArray())
        {
            var media = Arr(r, "media").ToList();
            list.Add(new ReleaseCandidate
            {
                Id = Str(r, "id"),
                Title = Str(r, "title"),
                Disambiguation = Str(r, "disambiguation"),
                ReleaseGroupId = r.TryGetProperty("release-group", out var rg) ? Str(rg, "id") : "",
                ArtistCredit = Credit(r),
                Type = TypeText(r),
                Country = Str(r, "country"),
                Date = Str(r, "date"),
                Label = Labels(r),
                Format = FormatText(media),
                TrackCount = Int(r, "track-count") is var n and > 0 ? n : media.Sum(m => Int(m, "track-count")),
                Score = Int(r, "score"),
                Source = LookupSource.MusicBrainz,
            });
        }
        return list;
    }

    public static ReleaseDetail ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var tracks = new List<ReleaseTrack>();
        var media = Arr(r, "media").ToList();
        var discNo = 0;
        foreach (var m in media)
        {
            discNo++;
            var pos = Int(m, "position") is var p and > 0 ? p : discNo;
            var n = 0;
            foreach (var t in Arr(m, "tracks"))
            {
                n++;
                var rec = t.TryGetProperty("recording", out var re) ? re : default;
                tracks.Add(new ReleaseTrack
                {
                    Disc = pos,
                    Number = Int(t, "position") is var tp and > 0 ? tp : n,
                    Title = Str(t, "title") is { Length: > 0 } title ? title : Str(rec, "title"),
                    Artist = t.TryGetProperty("artist-credit", out _) ? Credit(t) : Credit(rec),
                    ArtistId = FirstArtistId(t.TryGetProperty("artist-credit", out _) ? t : rec),
                    LengthMs = Long(t, "length") is var len and > 0 ? len : Long(rec, "length"),
                    RecordingId = Str(rec, "id"),
                    Composer = Composer(rec),
                });
            }
        }

        bool front = r.TryGetProperty("cover-art-archive", out var caa) && caa.ValueKind == JsonValueKind.Object &&
                     caa.TryGetProperty("front", out var f) && f.ValueKind == JsonValueKind.True;

        return new ReleaseDetail
        {
            Id = Str(r, "id"),
            ReleaseGroupId = r.TryGetProperty("release-group", out var rg) ? Str(rg, "id") : "",
            Title = Str(r, "title"),
            ArtistCredit = Credit(r),
            ArtistId = FirstArtistId(r),
            Label = Labels(r),
            Date = Str(r, "date"),
            Country = Str(r, "country"),
            Type = TypeText(r),
            Format = FormatText(media),
            Genres = Genres(r),
            Tracks = tracks,
            DiscCount = Math.Max(1, media.Count),
            HasFrontCover = front,
        };
    }

    /// <summary>Genres voted on the release group and the release, most votes first.</summary>
    private static List<string> Genres(JsonElement r)
    {
        var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Add(JsonElement owner)
        {
            foreach (var g in Arr(owner, "genres"))
            {
                var name = Str(g, "name");
                if (name.Length == 0) continue;
                votes[name] = votes.GetValueOrDefault(name) + Math.Max(1, Int(g, "count"));
            }
        }
        if (r.TryGetProperty("release-group", out var rg)) Add(rg);
        Add(r);
        return votes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => LookupText.GenreName(kv.Key)).ToList();
    }

    /// <summary>Composers of the recorded work ("composer" relations, else "writer"), joined with ", ".</summary>
    private static string Composer(JsonElement rec)
    {
        var composers = new List<string>();
        var writers = new List<string>();
        foreach (var rel in Arr(rec, "relations"))
        {
            if (Str(rel, "type") != "performance" || !rel.TryGetProperty("work", out var work)) continue;
            foreach (var wr in Arr(work, "relations"))
            {
                if (!wr.TryGetProperty("artist", out var a)) continue;
                var name = Str(a, "name");
                if (name.Length == 0) continue;
                var type = Str(wr, "type");
                if (type == "composer" && !composers.Contains(name)) composers.Add(name);
                else if (type == "writer" && !writers.Contains(name)) writers.Add(name);
            }
        }
        return string.Join(", ", composers.Count > 0 ? composers : writers);
    }

    private static string TypeText(JsonElement r)
    {
        var primary = r.TryGetProperty("release-group", out var rg) ? Str(rg, "primary-type") : "";
        return string.Join(" ", new[] { primary, Str(r, "status") }.Where(s => s.Length > 0));
    }

    private static string FormatText(List<JsonElement> media)
    {
        var formats = media.Select(m => Str(m, "format")).Where(s => s.Length > 0).ToList();
        if (formats.Count == 0) return "";
        // "2×CD" rather than "CD+CD"
        return string.Join(" + ", formats.GroupBy(f => f).Select(g => g.Count() > 1 ? $"{g.Count()}×{g.Key}" : g.Key));
    }

    private static string Labels(JsonElement r) => string.Join(", ",
        Arr(r, "label-info").Select(li => li.TryGetProperty("label", out var l) ? Str(l, "name") : "")
            .Where(s => s.Length > 0 && s != "[no label]").Distinct());

    /// <summary>Artist credit as printed: names plus join phrases ("A feat. B").</summary>
    private static string Credit(JsonElement owner)
    {
        if (owner.ValueKind != JsonValueKind.Object) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var c in Arr(owner, "artist-credit"))
        {
            var name = Str(c, "name");
            if (name.Length == 0 && c.TryGetProperty("artist", out var a)) name = Str(a, "name");
            sb.Append(name).Append(Str(c, "joinphrase"));
        }
        return sb.ToString().Trim();
    }

    private static string FirstArtistId(JsonElement owner)
    {
        var c = Arr(owner, "artist-credit").FirstOrDefault();
        return c.ValueKind == JsonValueKind.Object && c.TryGetProperty("artist", out var a) ? Str(a, "id") : "";
    }

    internal static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray() : [];

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    internal static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : 0;

    internal static long Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i)
            ? i : 0;

    internal static double Dbl(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
