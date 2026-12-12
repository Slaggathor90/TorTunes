using System.Text.Json;
using TorTunes.Core.Audio;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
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

    /// <summary>One line of the results table, with the same columns as Windows: Type, Country, Year, Album, Album artist, Publisher, Tracks, Source.</summary>
    public sealed record ResultDto(string Id, string Title, string Artist, string Type, string Country, string Year, string Publisher, int Tracks, string Source);

    private static ResultDto Result(ReleaseCandidate c) => new(c.Id, c.DisplayTitle, c.ArtistCredit, c.Type, c.Country, c.Year > 0 ? c.Year.ToString() : "", c.Label,
        c.TrackCount, c.Source == LookupSource.AcoustId ? $"AcoustID ({c.FilesMatched})" : c.Source);

    /// <summary>Edits Look Up Online built for Edit Album Tags, waiting for Save (or discarded on Cancel).</summary>
    public static readonly Dictionary<string, (List<(Track Track, TagChanges Changes)> Edits, bool? FolderCover)> Collected = [];

    private static readonly Dictionary<string, ReleaseDetail> Details = [];
    private static async Task<ReleaseDetail> Detail(string id)
    {
        lock (Details) if (Details.TryGetValue(id, out var d)) return d;
        var got = await MusicBrainz.GetReleaseAsync(id);
        lock (Details) Details[id] = got;
        return got;
    }

    /// <summary>The songs of the import in progress, when Look Up Online runs inside Import to Library (their ids are their positions in the scan).</summary>
    public static Func<IReadOnlyList<Track>>? ImportSources;

    /// <summary>The songs a request can name: the library's, or with <c>import: true</c> the ones waiting to be imported.</summary>
    public static IEnumerable<Track> Pool(LibraryService library, JsonElement args) =>
        Bool(args, "import") ? ImportSources?.Invoke() ?? [] : library.AllTracks;

    private static List<Track> Files(LibraryService library, JsonElement args)
    {
        var ids = args.GetProperty("ids").EnumerateArray().Select(x => x.GetInt64()).ToHashSet();
        return Pool(library, args).Where(t => ids.Contains(t.Id))
            .OrderBy(t => Math.Max(1, t.DiscNo)).ThenBy(t => t.TrackNo > 0 ? t.TrackNo : int.MaxValue).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void Register(Bridge bridge, LibraryService library, TagOperations tags)
    {
        var settings = new TorTunes.Shared.AppSettings(library.Db);

        // "Look Up Online": releases from MusicBrainz by name (plus the one the files are already tagged with).
        bridge.Add("lookup.search", async args =>
        {
            var files = Files(library, args);
            var artist = Str(args, "artist", ""); var album = Str(args, "album", "");
            var results = new List<ReleaseCandidate>();
            try
            {
                var known = files.Select(f => { try { return TagReader.ReadExtras(f.Path).MusicBrainzReleaseId; } catch { return ""; } })
                    .Where(x => x.Length > 0).GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                if (known != null)
                {
                    var d = await Detail(known);
                    results.Add(new ReleaseCandidate { Id = d.Id, Title = d.Title, ArtistCredit = d.ArtistCredit, Type = d.Type, Country = d.Country, Date = d.Date, Label = d.Label,
                        Format = d.Format, TrackCount = d.Tracks.Count, Source = LookupSource.FileTags });
                }
                if (artist.Trim().Length > 0 || album.Trim().Length > 0)
                {
                    var found = await MusicBrainz.SearchReleasesAsync(artist, album, Int(args, "tracks", 0));
                    results.AddRange(found.OrderByDescending(c => c.Score).ThenBy(c => Math.Abs(c.TrackCount - files.Count))
                        .ThenBy(c => c.Type.Contains("Official") ? 0 : 1).ThenBy(c => string.IsNullOrEmpty(c.Date) ? "9999" : c.Date, StringComparer.Ordinal));
                }
            }
            catch (LookupException ex) { throw new ArgumentException(ex.Message); }
            return new { results = results.DistinctBy(r => r.Id).Select(Result).ToList(), hasKey = settings.AcoustIdKey.Length > 0 };
        });

        // Identify by sound (AcoustID): needs the person's own key from Settings.
        bridge.Add("lookup.identify", async args =>
        {
            var key = settings.AcoustIdKey;
            if (key.Length == 0) throw new ArgumentException("Identify by sound needs an AcoustID key. Add it in Settings.");
            var files = Files(library, args);
            var perFile = new IReadOnlyList<AcoustIdMatch>[files.Count];
            try
            {
                using var client = new AcoustIdClient(key);
                using var gate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
                await Task.WhenAll(files.Select(async (f, i) =>
                {
                    try
                    {
                        string fp; await gate.WaitAsync();
                        try { fp = await Fingerprinter.ComputeAsync(f.Path); } finally { gate.Release(); }
                        perFile[i] = await client.LookupAsync(fp, (int)Math.Round(f.DurationMs / 1000.0));
                    }
                    catch (LookupException ex) when (!ex.Fatal) { perFile[i] = []; }
                }));
            }
            catch (LookupException ex) { throw new ArgumentException(ex.Message); }
            return new { results = AcoustIdParser.Aggregate(perFile).Select(Result).ToList() };
        });

        // One release in full, with each of the person's files paired with a track.
        bridge.Add("lookup.release", async args =>
        {
            var files = Files(library, args);
            ReleaseDetail d;
            try { d = await Detail(Str(args, "releaseId")); } catch (LookupException ex) { throw new ArgumentException(ex.Message); }
            var extras = files.Select(f => { try { return TagReader.ReadExtras(f.Path); } catch { return new TagReader.Extras("", "", ""); } }).ToList();
            var align = files.Select((f, i) => new AlignFile(i, f.DiscNo, f.TrackNo, f.Title, f.DurationMs, Path.GetFileName(f.Path),
                extras[i].MusicBrainzTrackId.Length > 0 ? new HashSet<string> { extras[i].MusicBrainzTrackId } : null)).ToList();
            var slots = TrackAligner.Align(d.Tracks, align);
            var composers = d.Tracks.Select(t => t.Composer).Where(c => c.Length > 0).Distinct().ToList();
            var feat = settings.FeaturedInTitle;
            var rows = slots.Select(s =>
            {
                var file = s.File is int i ? files[i] : null;
                string artist = s.Track?.Artist ?? file?.Artist ?? "", title = s.Track?.Title ?? file?.Title ?? "";
                if (feat) (artist, title) = Featuring.MoveToTitle(artist, title);
                return new { fileId = file?.Id, fileName = file == null ? null : Path.GetFileName(file.Path), filePath = file?.Path ?? "", hasTrack = s.Track != null,
                    newMs = s.Track?.LengthMs ?? 0, origTitle = file?.DisplayTitle ?? "", origArtist = file?.Artist ?? "", origMs = file?.DurationMs ?? 0,
                    origNumber = file?.TrackNo ?? 0, origDisc = file?.DiscNo ?? 0,
                    baseArtist = s.Track?.Artist ?? file?.Artist ?? "", baseTitle = s.Track?.Title ?? file?.Title ?? "",
                    number = s.Track?.Number ?? file?.TrackNo ?? 0, disc = s.Track?.Disc ?? file?.DiscNo ?? 0, title, artist,
                    composer = s.Track?.Composer ?? "", recordingId = s.Track?.RecordingId ?? "", artistId = s.Track?.ArtistId ?? "", discTotalTracks = s.Track == null ? 0 : d.TracksOnDisc(s.Track.Disc) };
            }).ToList();
            var library2 = Grouping.GenreNames(library.AllTracks);
            return new
            {
                id = d.Id, feat, type = d.Type, groupId = d.ReleaseGroupId, artistId = d.ArtistId, title = d.Title, artist = d.ArtistCredit, label = d.Label, year = d.Year, discCount = d.DiscCount,
                genres = d.Genres.Select(g => library2.FirstOrDefault(x => string.Equals(x, g.Trim(), StringComparison.OrdinalIgnoreCase)) ?? g).ToList(),
                composer = composers.Count == 1 && d.Tracks.All(t => t.Composer.Length > 0) ? composers[0] : "",
                composerPerSong = composers.Count > 1 || (composers.Count == 1 && d.Tracks.Any(t => t.Composer.Length == 0)),
                rows,
            };
        });

        // "Move feat. artists to the title" for the rows as they stand; the app keeps the originals so it can switch back.
        bridge.Add("lookup.feat", args =>
        {
            if (args.TryGetProperty("remember", out var rem) && rem.ValueKind == JsonValueKind.True) settings.FeaturedInTitle = Bool(args, "on"); // as Windows: the tick is remembered
            return Task.FromResult<object?>(new
        {
            items = args.GetProperty("items").EnumerateArray().Select(i =>
            {
                string a = i.GetProperty("artist").GetString() ?? "", t = i.GetProperty("title").GetString() ?? "";
                var (na, nt) = Bool(args, "on") ? Featuring.MoveToTitle(a, t) : (a, t);
                return new { artist = na, title = nt, hasFeatured = Featuring.HasFeatured(a) };
            }).ToList(),
        });
        });

        // The release's front cover as a picture file, for the preview in Look Up Online.
        bridge.Add("lookup.cover", async args =>
        {
            var group = Str(args, "groupId", "");
            var bytes = await MusicBrainz.GetFrontCoverAsync(Str(args, "releaseId"), group.Length > 0 ? group : null, 600);
            if (bytes == null) return new { path = (string?)null };
            var path = Path.Combine(Path.GetTempPath(), $"tortunes-lookup-{Guid.NewGuid():N}.jpg");
            await File.WriteAllBytesAsync(path, bytes);
            return new { path };
        });

        // Writes what the person left ticked. fields: only the album fields to write (absent = leave alone). Undoable like any tag edit.
        bridge.Add("lookup.apply", async args =>
        {
            var byId = Pool(library, args).ToDictionary(t => t.Id);
            var f = args.GetProperty("fields");
            string? S(string n) => f.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;
            int? I(string n) => S(n) is { } t ? (int.TryParse(t, out var x) ? x : 0) : null;
            var releaseId = Str(args, "releaseId"); var groupId = Str(args, "groupId", ""); var releaseArtistId = Str(args, "artistId", "");
            byte[]? cover = null;
            if (Bool(args, "cover"))
                cover = await MusicBrainz.GetFrontCoverAsync(releaseId, groupId.Length > 0 ? groupId : null, tags.CoverDownloadSize)
                    ?? throw new ArgumentException("Couldn't download the cover. Untick Artwork to write without it.");
            var edits = new List<(Track, TagChanges)>();
            foreach (var r in args.GetProperty("rows").EnumerateArray())
            {
                if (!byId.TryGetValue(r.GetProperty("fileId").GetInt64(), out var file)) continue;
                var hasTrack = r.GetProperty("hasTrack").GetBoolean();
                var c = new TagChanges
                {
                    Title = r.GetProperty("title").GetString()!.Trim(), Artist = r.GetProperty("artist").GetString()!.Trim(),
                    TrackNo = r.GetProperty("number").GetInt32() is var n && n > 0 ? n : (hasTrack ? 0 : null),
                };
                if (hasTrack)
                {
                    c.TrackTotal = r.GetProperty("discTotalTracks").GetInt32();
                    c.MusicBrainzReleaseId = releaseId; c.MusicBrainzReleaseGroupId = groupId;
                    c.MusicBrainzTrackId = r.GetProperty("recordingId").GetString(); c.MusicBrainzArtistId = r.GetProperty("artistId").GetString();
                    c.MusicBrainzReleaseArtistId = releaseArtistId;
                }
                if (S("albumArtist") is { } aa) c.AlbumArtist = aa;
                if (S("composer") is { } comp) c.Composer = comp.Length > 0 ? comp : r.GetProperty("composer").GetString() ?? "";
                if (S("album") is { } al) c.Album = al;
                if (S("publisher") is { } pub) c.Publisher = pub;
                if (I("discTotal") is { } dt) { c.DiscNo = I("disc") is > 0 and var dn ? dn : r.GetProperty("disc").GetInt32(); c.DiscTotal = dt; }
                if (I("year") is { } y) c.Year = y;
                if (S("genre") is { } ge) c.Genre = ge;
                if (cover != null) c.Cover = cover;
                edits.Add((file, c));
            }
            bool? folder = args.TryGetProperty("folderCover", out var fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False ? fc.ValueKind == JsonValueKind.True : null;
            // collect: keep the edits under a token for Edit Album Tags to fold into its own batch (nothing is written now)
            if (Bool(args, "collect"))
            {
                var token = Guid.NewGuid().ToString("N");
                lock (Collected) Collected[token] = (edits, folder);
                return new { token, count = edits.Count, folderCover = folder == true };
            }
            var saved = await tags.ApplyEachAsync(edits, tags.CoverOptionsFromSettings(folder));
            return new { saved };
        });
        bridge.Add("lookup.discard", args => { lock (Collected) foreach (var t in args.GetProperty("tokens").EnumerateArray()) Collected.Remove(t.GetString() ?? ""); return Task.FromResult<object?>(null); });

        // Every edition's own cover (the same artwork once), or the album's cover when no edition has one. Thumbnails come back as base64.
        bridge.Add("cover.search", async args =>
        {
            var artist = Str(args, "artist", ""); var album = Str(args, "album", "");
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
