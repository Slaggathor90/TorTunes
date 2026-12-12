using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TorTunes.Core.Data;

namespace TorTunes.Sync;

/// <summary>
/// The files the TorTunes for JM21 app reads from {target}/.tortunes/ (SYNC-FORMAT.md, the contract between the
/// two apps: follow it to the letter). favorites.json is shared with the app and is never deleted.
/// </summary>
public static class PlayerFiles
{
    public const int FormatVersion = 1;
    public const string FavoritesName = "favorites.json";
    public const string LibraryName = "library.json";

    public static string FavoritesPath(string target) => Path.Combine(ManifestFile.Dir(target), FavoritesName);
    public static string LibraryPath(string target) => Path.Combine(ManifestFile.Dir(target), LibraryName);

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep "é" readable
    };

    // ---------- favorites.json ----------

    private sealed class FavoritesDoc
    {
        public int FormatVersion { get; set; } = PlayerFiles.FormatVersion;
        public List<FavoriteDto> Items { get; set; } = [];
    }

    private sealed class FavoriteDto
    {
        public string Type { get; set; } = "";
        public string Id { get; set; } = "";
        public bool Favorite { get; set; }
        public string ChangedAt { get; set; } = "";
    }

    /// <summary>The result of reading favorites.json: the items, or why it couldn't be read. Missing is not an error.</summary>
    public sealed record FavoritesRead(bool Exists, IReadOnlyList<FavoriteItem> Items, string? Error);

    /// <summary>Reads the card's favorites.json. Items with an unreadable time or empty id are skipped.</summary>
    public static FavoritesRead ReadFavorites(string target)
    {
        var path = FavoritesPath(target);
        if (!File.Exists(path)) return new(false, [], null);
        try
        {
            var doc = JsonSerializer.Deserialize<FavoritesDoc>(File.ReadAllText(path), Json) ?? throw new JsonException("empty file");
            var items = new List<FavoriteItem>();
            foreach (var i in doc.Items ?? [])
            {
                if (string.IsNullOrEmpty(i.Id) || string.IsNullOrEmpty(i.Type)) continue;
                if (!DateTime.TryParse(i.ChangedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
                    continue;
                items.Add(new FavoriteItem(i.Type, i.Id, i.Favorite, WholeSeconds(at.Ticks)));
            }
            return new(true, items, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(true, [], ex.Message);
        }
    }

    /// <summary>Writes all favorites to the card's favorites.json (temp file + rename).</summary>
    public static void WriteFavorites(string target, IEnumerable<FavoriteItem> items)
    {
        var doc = new FavoritesDoc
        {
            Items = items.OrderBy(i => i.Type, StringComparer.Ordinal).ThenBy(i => i.Uid, StringComparer.Ordinal)
                .Select(i => new FavoriteDto { Type = i.Type, Id = i.Uid, Favorite = i.Favorite, ChangedAt = Time(i.ChangedTicks) }).ToList(),
        };
        WriteAtomically(FavoritesPath(target), JsonSerializer.Serialize(doc, Json));
    }

    /// <summary>
    /// True when the card's favorites and the desktop's differ, so a sync has something to do even if no song changed:
    /// the card brings changes, or the file needs rewriting. A broken file doesn't count (it's left alone).
    /// </summary>
    public static bool FavoritesNeedSync(FavoritesRead card, IReadOnlyList<FavoriteItem> desktop)
    {
        if (card.Error != null) return false;
        var mine = desktop.Select(Normal).ToHashSet();
        var theirs = card.Items.Where(i => FavoriteType.IsKnown(i.Type)).Select(Normal).ToHashSet();
        return !mine.SetEquals(theirs);
        static FavoriteItem Normal(FavoriteItem i) => i with { ChangedTicks = WholeSeconds(i.ChangedTicks) };
    }

    // ---------- library.json ----------

    public sealed class LibraryDoc
    {
        public int FormatVersion { get; set; } = PlayerFiles.FormatVersion;
        public string GeneratedAt { get; set; } = "";
        public string Generator { get; set; } = "";
        public string PresetName { get; set; } = "";
        public List<RecentDto> RecentlyAdded { get; set; } = [];
        public List<ArtistDto> Artists { get; set; } = [];
        public List<AlbumDto> Albums { get; set; } = [];
        public List<TrackDto> Tracks { get; set; } = [];
        public List<PlaylistDto> Playlists { get; set; } = [];
    }

    public sealed record RecentDto(string AlbumId, string AddedAt);
    public sealed record ArtistDto(string Id, string Name, string SortName);
    public sealed record AlbumDto(string Id, string Title, string ArtistId, int Year, string Genre, string? Cover, List<string> TrackIds);
    public sealed record TrackDto(string Id, string Path, string Title, string Artist, string ArtistId, string AlbumId,
        int DiscNo, int TrackNo, long DurationMs, string Format, string Waveform);
    public sealed record PlaylistDto(string Id, string Name, List<string> TrackIds);

    /// <summary>A playlist the preset selects: its stable id, name and songs (library track ids, in order).</summary>
    public sealed record PlaylistInfo(string Uid, string Name, IReadOnlyList<long> TrackIds);

    public const int RecentlyAddedMax = 50;

    public static string Generator =>
        "TorTunes Desktop " + (typeof(PlayerFiles).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}" : "");

    /// <summary>
    /// Builds library.json from what is on the card per the manifest (SYNC-FORMAT.md): only songs actually there, and
    /// albums, artists and playlists made of those songs. <paramref name="byMasterKey"/> finds each copy's master.
    /// </summary>
    public static LibraryDoc BuildLibrary(string presetName, IEnumerable<Models.ManifestEntry> manifest,
        IReadOnlyDictionary<string, Core.Models.Track> byMasterKey, IReadOnlyDictionary<string, byte[]> waveforms,
        IEnumerable<PlaylistInfo> playlists, DateTime now)
    {
        var entries = manifest.ToList();
        var songs = entries
            .Where(e => e.Kind == Models.EntryKind.Track && e.OutSize != Models.ManifestEntry.EditingSize)
            .Select(e => (Entry: e, Track: byMasterKey.GetValueOrDefault(e.MasterKey)))
            .Where(x => x.Track is { Uid.Length: > 0, AlbumUid.Length: > 0, ArtistUid.Length: > 0 })
            .Select(x => (x.Entry, Track: x.Track!))
            .DistinctBy(x => x.Track.Uid)
            .ToList();
        var covers = entries.Where(e => e.Kind == Models.EntryKind.Cover && e.Action != SyncPlanner.CoverFailed)
            .ToDictionary(e => e.MasterRelPath, e => e.DestPath);

        var doc = new LibraryDoc { GeneratedAt = Time(now), Generator = Generator, PresetName = presetName };
        var byAlbum = songs.GroupBy(s => s.Track.AlbumUid).ToList();

        foreach (var g in byAlbum)
        {
            var ordered = Core.Library.Grouping.SortTracks(g.Select(s => s.Track));
            var album = new Core.Library.Album { Tracks = ordered };
            var first = ordered[0];
            doc.Albums.Add(new AlbumDto(g.Key, Core.Library.Grouping.AlbumOf(first), first.ArtistUid, album.Year, album.Genre.Trim(),
                covers.GetValueOrDefault(SyncPlanner.CoverKey(g.Key)), ordered.Select(t => t.Uid).ToList()));
        }
        doc.Albums = doc.Albums.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

        doc.Artists = songs.GroupBy(s => s.Track.ArtistUid)
            .Select(g => { var name = Core.Library.Grouping.ArtistOf(g.First().Track); return new ArtistDto(g.Key, name, Core.Library.Grouping.SortName(name)); })
            .OrderBy(a => a.SortName, StringComparer.CurrentCultureIgnoreCase).ToList();

        doc.Tracks = songs.OrderBy(s => s.Entry.DestPath, StringComparer.OrdinalIgnoreCase).Select(s =>
        {
            var t = s.Track;
            return new TrackDto(t.Uid, s.Entry.DestPath.Replace('\\', '/'), t.DisplayTitle,
                string.IsNullOrWhiteSpace(t.Artist) ? Core.Library.Grouping.ArtistOf(t) : t.Artist.Trim(),
                t.ArtistUid, t.AlbumUid, Math.Max(1, t.DiscNo), t.TrackNo, t.DurationMs, CopyFormat(s.Entry, t),
                waveforms.TryGetValue(t.AudioHash, out var w) && w.Length > 0 ? Convert.ToBase64String(w) : "");
        }).ToList();

        doc.RecentlyAdded = byAlbum
            .Select(g => (Album: g.Key, At: g.Max(s => FirstSynced(s.Entry))))
            .OrderByDescending(x => x.At).ThenBy(x => x.Album, StringComparer.Ordinal)
            .Take(RecentlyAddedMax)
            .Select(x => new RecentDto(x.Album, Time(x.At))).ToList();

        var onCard = songs.ToDictionary(s => s.Track.Id, s => s.Track.Uid);
        doc.Playlists = playlists
            .Select(p => new PlaylistDto(p.Uid, p.Name, p.TrackIds.Where(onCard.ContainsKey).Select(id => onCard[id]).ToList()))
            .ToList();
        return doc;
    }

    private static DateTime FirstSynced(Models.ManifestEntry e) => e.FirstSyncedAt == default ? e.SyncedAt : e.FirstSyncedAt;

    /// <summary>The copy on the card, e.g. "FLAC 16/44.1" (after any conversion) or "MP3 320 kbps" (copied as-is).</summary>
    public static string CopyFormat(Models.ManifestEntry e, Core.Models.Track master)
    {
        var copy = master.Clone();
        if (Enum.TryParse<Core.Models.AudioCodec>(e.OutCodec, ignoreCase: true, out var codec)) copy.Codec = codec;
        if (e.OutBitDepth > 0) copy.BitDepth = e.OutBitDepth;
        if (e.OutSampleRate > 0) copy.SampleRate = e.OutSampleRate;
        // A song converted to MP3 or AAC has the bit rate the rule chose (the signature ends in "|192k"), not the master's.
        if (e.Action == "converted" && copy.Codec is Core.Models.AudioCodec.Mp3 or Core.Models.AudioCodec.Aac)
            copy.Bitrate = System.Text.RegularExpressions.Regex.Match(e.ProfileHash, @"\|(\d+)k$") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
        return copy.FormatLabel;
    }

    /// <summary>
    /// True when library.json is missing, or older than the newest manifest change (a sync stopped after writing songs
    /// but before library.json). Allows for FAT's 2-second file times.
    /// </summary>
    public static bool LibraryNeedsWrite(string target, IReadOnlyCollection<Models.ManifestEntry> manifest)
    {
        var file = new FileInfo(LibraryPath(target));
        if (!file.Exists) return true;
        if (manifest.Count == 0) return false;
        var newest = manifest.Max(e => e.SyncedAt.ToUniversalTime());
        return file.LastWriteTimeUtc < newest.AddSeconds(-2);
    }

    public static void WriteLibrary(string target, LibraryDoc doc) => WriteAtomically(LibraryPath(target), JsonSerializer.Serialize(doc, Json));

    /// <summary>What library.json and favorites.json would hold after this plan runs (for a dry run; writes nothing).</summary>
    public sealed record PreviewCounts(int Tracks, int Albums, int Artists, int Covers, int Favorites);

    public static PreviewCounts Preview(SyncPlan plan, IReadOnlyList<FavoriteItem> favorites)
    {
        var songs = plan.Items.Where(i => i.Action != PlanAction.Delete && i.Track != null).Select(i => i.Track!).ToList();
        return new PreviewCounts(songs.Count, songs.Select(t => t.AlbumUid).Distinct().Count(), songs.Select(t => t.ArtistUid).Distinct().Count(),
            plan.Covers.Count(c => c.Action != PlanAction.Delete), favorites.Count(f => f.Favorite));
    }

    // ---------- shared ----------

    /// <summary>UTC time as in SYNC-FORMAT.md: "2026-12-01T20:14:03Z".</summary>
    public static string Time(long utcTicks) => new DateTime(utcTicks, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string Time(DateTime t) => Time(t.ToUniversalTime().Ticks);

    private static long WholeSeconds(long ticks) => ticks - ticks % TimeSpan.TicksPerSecond;

    /// <summary>Writes a text file next to its final name and renames it into place, so the app never reads half a file.</summary>
    internal static void WriteAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, SyncEngine.TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".json");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                w.Write(text);
                w.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}
