using System.Text.Json;
using TorTunes.Core.Audio;
using TorTunes.Core.Lookup;
using TorTunes.Core.Tags;
using TorTunes.Shared;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>"Find Cover Art" (MusicBrainz editions, covers from the Cover Art Archive). Only runs when the person asks; the same client and rules as Windows.</summary>
public static class LookupMethods
{
    private const int MaxReleases = 25;
    private static readonly MusicBrainzClient MusicBrainz = new();

    public sealed record CoverChoice(string ReleaseId, string? ReleaseGroupId, string Title, string Info, int Order, string Thumb);

    public static void Register(Bridge bridge, LibraryService library, TagOperations tags)
    {
        // Every edition's own cover (the same artwork once), or the album's cover when no edition has one. Thumbnails come back as base64.
        bridge.Add("cover.search", async args =>
        {
            var artist = Str(args, "artist"); var album = Str(args, "album");
            if (artist.Trim().Length == 0 && album.Trim().Length == 0) throw new ArgumentException("Type the album name (and artist) and click Find.");
            try
            {
                var found = await MusicBrainz.SearchReleasesAsync(artist, album, 0);
                var releases = found.OrderByDescending(c => c.Score).ThenBy(c => c.Type.Contains("Official") ? 0 : 1)
                    .ThenBy(c => string.IsNullOrEmpty(c.Date) ? "9999" : c.Date, StringComparer.Ordinal).Take(MaxReleases).ToList();
                if (releases.Count == 0) return new { covers = new List<CoverChoice>(), message = "MusicBrainz found nothing. Try a shorter album name." };
                var covers = await Fetch(releases, useGroup: false);
                if (covers.Count == 0)
                    covers = await Fetch(releases.Where(r => r.ReleaseGroupId.Length > 0).DistinctBy(r => r.ReleaseGroupId).ToList(), useGroup: true);
                return new { covers, message = covers.Count == 0 ? "The Cover Art Archive has no covers for this album." : "" };
            }
            catch (LookupException ex) { throw new ArgumentException(ex.Message); }
        });

        // Downloads the picked cover at full size and writes only the artwork.
        bridge.Add("cover.apply", async args =>
        {
            var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToHashSet();
            var songs = library.AllTracks.Where(t => ids.Contains(t.Id)).ToList();
            var group = args.TryGetProperty("groupId", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
            var bytes = await MusicBrainz.GetFrontCoverAsync(Str(args, "releaseId"), group, tags.CoverDownloadSize)
                ?? throw new ArgumentException("That cover isn't available any more. Pick another one.");
            bool? folder = args.TryGetProperty("folderCover", out var fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False ? fc.ValueKind == JsonValueKind.True : null;
            var saved = await tags.ApplyAsync(songs, new TagChanges { Cover = bytes }, tags.CoverOptionsFromSettings(folder));
            return new { saved };
        });
    }

    private static async Task<List<CoverChoice>> Fetch(List<ReleaseCandidate> releases, bool useGroup)
    {
        var result = new List<(CoverChoice Choice, ulong Look)>();
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(releases.Select(async (r, order) =>
        {
            byte[]? bytes;
            await gate.WaitAsync();
            try { bytes = await MusicBrainz.GetFrontCoverAsync(r.Id, useGroup ? r.ReleaseGroupId : null, 250); }
            catch { return; }
            finally { gate.Release(); }
            if (bytes == null || ImageTools.LookFingerprint(bytes) is not ulong look) return;
            var info = string.Join(" · ", new[] { r.Year > 0 ? r.Year.ToString() : "", r.Country, r.Format }.Where(s => s.Length > 0));
            lock (result) result.Add((new CoverChoice(r.Id, useGroup ? r.ReleaseGroupId : null, r.DisplayTitle, info, order, Convert.ToBase64String(bytes)), look));
        }));
        // The same artwork is often uploaded for many editions: keep it once, under the best-ranked edition.
        var kept = new List<(CoverChoice Choice, ulong Look)>();
        foreach (var item in result.OrderBy(x => x.Choice.Order))
            if (!kept.Any(k => ImageTools.LooksAlike(k.Look, item.Look))) kept.Add(item);
        return kept.Select(k => k.Choice).ToList();
    }
}
