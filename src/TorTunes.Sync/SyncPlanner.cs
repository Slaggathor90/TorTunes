using TorTunes.Core;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum PlanAction
{
    /// <summary>Not on the destination yet: copy or convert.</summary>
    Add,
    /// <summary>Audio or the file's profile outcome changed: re-copy or re-encode.</summary>
    Replace,
    /// <summary>Only tags or art changed: rewrite tags on the copy, no re-conversion.</summary>
    UpdateTags,
    /// <summary>Only the destination path changed (e.g. naming pattern).</summary>
    Move,
    /// <summary>Destination copy is missing or the wrong size: re-create it.</summary>
    Repair,
    /// <summary>No longer selected, or the master is gone: delete the copy.</summary>
    Delete,
    Unchanged,
}

public sealed class PlanItem
{
    public PlanAction Action { get; init; }
    public Track? Track { get; init; }
    public ManifestEntry? Existing { get; init; }
    /// <summary>Destination path relative to the target folder ('/' separated).</summary>
    public string DestPath { get; init; } = "";
    public FileDecision? Decision { get; init; }
    public string Signature { get; init; } = "";
    /// <summary>Bytes the new copy will take (estimated for conversions).</summary>
    public long EstimatedSize { get; init; }
    /// <summary>Bytes the current copy takes on the destination (0 if none).</summary>
    public long ExistingSize { get; init; }
    public string Reason { get; init; } = "";

    public bool PathChanged => Existing != null && !PathUtil.RelComparer.Equals(Existing.DestPath, DestPath);
    public bool WritesFile => Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair or PlanAction.UpdateTags;
    public bool NeedsConversion => Action is PlanAction.Add or PlanAction.Replace or PlanAction.Repair && Decision?.Action == FileAction.Convert;
}

/// <summary>A playlist exported to the destination as .m3u8 (SPEC §7.1).</summary>
public sealed class PlanPlaylist
{
    public long Id { get; init; }
    /// <summary>What the manifest calls this playlist: the same on every computer (see <see cref="SyncPlanner.PlaylistKey(long, string?)"/>).</summary>
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Path relative to the target folder, e.g. "Playlists/Road trip.m3u8".</summary>
    public string DestPath { get; init; } = "";
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public PlanAction Action { get; init; }
    public ManifestEntry? Existing { get; init; }
}

/// <summary>An album cover for the JM21 player at .tortunes/covers/&lt;albumId&gt;.jpg (JM21 step 5).</summary>
public sealed class PlanCover
{
    public string AlbumUid { get; init; } = "";
    /// <summary>Path relative to the target folder.</summary>
    public string DestPath { get; init; } = "";
    /// <summary>Song whose embedded art is used, or null when the art comes from <see cref="FolderArt"/>.</summary>
    public Track? Source { get; init; }
    /// <summary>cover.jpg (or similar) in the album's folder, when no song has embedded art.</summary>
    public string? FolderArt { get; init; }
    /// <summary>Identifies the source picture; the cover is rewritten only when this changes.</summary>
    public string Hash { get; init; } = "";
    public PlanAction Action { get; init; }
    public ManifestEntry? Existing { get; init; }
}

public sealed class SyncPlan
{
    public List<PlanPlaylist> Playlists { get; init; } = [];
    public List<PlanCover> Covers { get; init; } = [];
    public required Preset Preset { get; init; }
    public required string TargetDir { get; init; }
    public required List<PlanItem> Items { get; init; }
    public required List<ManifestEntry> Manifest { get; init; }
    public long FreeBytes { get; init; }
    public long TotalBytes { get; init; }

    /// <summary>Safety margin kept free on the destination.</summary>
    public const long Margin = 32L * 1024 * 1024;

    public IEnumerable<PlanItem> Of(PlanAction a) => Items.Where(i => i.Action == a);
    public int Count(PlanAction a) => Items.Count(i => i.Action == a);

    /// <summary>Music currently on the destination from this preset.</summary>
    public long SyncedBytes => Manifest.Sum(e => Math.Max(0, e.OutSize));
    /// <summary>New data to write (adds, replacements, repairs, tag rewrites).</summary>
    public long ToAddBytes => Items.Where(i => i.WritesFile).Sum(i => i.EstimatedSize);
    /// <summary>Existing copies that go away (deletes, plus old versions of replaced/rewritten files).</summary>
    public long ToRemoveBytes => Items.Where(i => i.Action == PlanAction.Delete || i.WritesFile).Sum(i => i.ExistingSize);
    /// <summary>Synced music that stays as it is.</summary>
    public long KeptBytes => Math.Max(0, SyncedBytes - ToRemoveBytes);
    public long OtherBytes => Math.Max(0, TotalBytes - FreeBytes - SyncedBytes);
    public long ProjectedFree => FreeBytes + ToRemoveBytes - ToAddBytes;
    public bool Fits => ProjectedFree >= Margin;
    public bool HasChanges => Items.Any(i => i.Action != PlanAction.Unchanged) || Playlists.Any(p => p.Action != PlanAction.Unchanged) ||
                              Covers.Any(c => c.Action != PlanAction.Unchanged) || FavoritesNeedSync || LibraryNeedsWrite;

    /// <summary>library.json is missing, or older than the last change on the card (a sync stopped before writing it).</summary>
    public bool LibraryNeedsWrite { get; init; }

    /// <summary>The card's favorites.json and the desktop's favorites differ (JM21 step 6).</summary>
    public bool FavoritesNeedSync { get; init; }
    public long NetChange => ToAddBytes - ToRemoveBytes;
}

/// <summary>Works out what a sync would do (SPEC §7.4 change detection) without touching anything.</summary>
public static class SyncPlanner
{
    public static string TargetDir(string destinationRoot, Preset p) =>
        PathUtil.Normalize(string.IsNullOrWhiteSpace(p.TargetSubfolder) ? destinationRoot : Path.Combine(destinationRoot, p.TargetSubfolder.Trim('\\', '/')));

    public static SyncPlan Plan(Preset preset, string destinationRoot, IReadOnlyList<Track> library,
        Func<long, IReadOnlyList<Track>> playlistTracks, List<ManifestEntry> manifest, IStorageInfo? storage = null,
        DestinationSnapshot? snapshot = null, Func<long, string?>? playlistName = null,
        IReadOnlyList<Core.Data.FavoriteItem>? favorites = null, Func<long, string?>? playlistUid = null, bool offline = false)
    {
        var target = TargetDir(destinationRoot, preset);
        var snap = snapshot ?? DestinationSnapshot.Take(target);
        var selected = SelectionResolver.Resolve(preset.Selection, library, playlistTracks)
            .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var trackEntries = manifest.Where(e => e.Kind == EntryKind.Track).ToList();
        var byMaster = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        foreach (var e in trackEntries.Where(e => e.MasterKey.Length > 0))
            byMaster.TryAdd(e.MasterKey, e);
        var ownedPaths = manifest.Select(e => SyncStore.DestKey(e.DestPath)).ToHashSet();

        var multiDisc = library.GroupBy(Grouping.AlbumKey)
            .ToDictionary(g => g.Key, g => g.Any(t => t.DiscTotal > 1) || g.Select(t => Math.Max(1, t.DiscNo)).Distinct().Count() > 1);

        // Work out the wanted path for each selected track.
        var wanted = selected.Select(t =>
        {
            var d = ConversionRules.Decide(t, preset.Profile);
            var path = PathNaming.Build(preset.NamingPattern, t, d.OutExtension, multiDisc.GetValueOrDefault(Grouping.AlbumKey(t)));
            byMaster.TryGetValue(PathUtil.Key(t.Path), out var existing);
            return (Track: t, Decision: d, Path: path, Existing: existing);
        }).ToList();

        // Claim paths: tracks already at their wanted path first, then everyone else. Never take a path that holds
        // a file we didn't create; add " (2)" etc. instead.
        var claimed = new HashSet<string>();
        var finalPath = new Dictionary<Track, string>();
        foreach (var w in wanted.Where(w => w.Existing != null && SyncStore.DestKey(w.Existing.DestPath) == SyncStore.DestKey(w.Path)))
        {
            claimed.Add(SyncStore.DestKey(w.Path));
            finalPath[w.Track] = w.Existing!.DestPath;
        }
        foreach (var w in wanted.Where(w => !finalPath.ContainsKey(w.Track)))
        {
            var p = w.Path;
            for (int n = 2; claimed.Contains(SyncStore.DestKey(p)) || (snap.Exists(p) && !ownedPaths.Contains(SyncStore.DestKey(p))); n++)
                p = WithSuffix(w.Path, n);
            claimed.Add(SyncStore.DestKey(p));
            finalPath[w.Track] = p;
        }

        var items = new List<PlanItem>();
        var keptEntries = new HashSet<ManifestEntry>();
        foreach (var w in wanted)
        {
            var t = w.Track;
            var sig = w.Decision.Signature(preset.CoverMode, preset.CoverMaxPx);
            var dest = finalPath[t];
            var estimate = Estimate(t, w.Decision);
            var e = w.Existing;
            if (e == null)
            {
                items.Add(new PlanItem { Action = PlanAction.Add, Track = t, DestPath = dest, Decision = w.Decision, Signature = sig, EstimatedSize = estimate, Reason = w.Decision.Reason });
                continue;
            }
            keptEntries.Add(e);
            var onDisk = snap.Size(e.DestPath);
            long existingSize = onDisk ?? 0;
            PlanAction action;
            string reason;
            if (e.OutSize == ManifestEntry.EditingSize) { action = PlanAction.Repair; reason = "An earlier tag update was interrupted"; }
            else if (onDisk == null) { action = PlanAction.Repair; reason = "Missing on destination"; }
            else if (onDisk != e.OutSize) { action = PlanAction.Repair; reason = "Size on destination doesn't match"; }
            else if (e.MasterAudioHash != t.AudioHash) { action = PlanAction.Replace; reason = "Audio changed"; }
            else if (e.ProfileHash != sig) { action = PlanAction.Replace; reason = "Profile change affects this file"; }
            else if (e.MasterTagHash != t.TagHash) { action = PlanAction.UpdateTags; reason = "Tags or art changed"; }
            else if (!PathUtil.RelComparer.Equals(e.DestPath, dest)) { action = PlanAction.Move; reason = "Destination name changed"; }
            else { action = PlanAction.Unchanged; reason = ""; }

            items.Add(new PlanItem
            {
                Action = action, Track = t, Existing = e, DestPath = dest, Decision = w.Decision, Signature = sig,
                EstimatedSize = action == PlanAction.UpdateTags ? e.OutSize : action is PlanAction.Unchanged or PlanAction.Move ? 0 : estimate,
                ExistingSize = existingSize, Reason = reason,
            });
        }

        var libraryKeys = library.Select(t => PathUtil.Key(t.Path)).ToHashSet();
        foreach (var e in trackEntries.Where(e => !keptEntries.Contains(e)))
        {
            items.Add(new PlanItem
            {
                Action = PlanAction.Delete, Existing = e, DestPath = e.DestPath, ExistingSize = snap.Size(e.DestPath) ?? 0,
                Reason = !libraryKeys.Contains(e.MasterKey) ? "Master no longer in the library" : "No longer selected",
            });
        }

        var playlists = PlanPlaylists(preset, target, items, manifest, snap, playlistTracks, playlistName, playlistUid);
        // JM21 player files (SPEC §7.6), only when the preset writes them.
        var player = preset.WritePlayerFiles;
        var covers = player ? PlanCovers(items, manifest, snap) : [];
        var favoritesNeedSync = !offline && player && favorites != null && PlayerFiles.FavoritesNeedSync(PlayerFiles.ReadFavorites(target), favorites);
        var libraryNeedsWrite = !offline && player && PlayerFiles.LibraryNeedsWrite(target, manifest);

        var (free, total) = (storage ?? new DriveStorageInfo()).Get(destinationRoot);
        return new SyncPlan { Preset = preset, TargetDir = target, Items = items, Playlists = playlists, Covers = covers, FavoritesNeedSync = favoritesNeedSync, LibraryNeedsWrite = libraryNeedsWrite, Manifest = manifest, FreeBytes = free, TotalBytes = total };
    }

    public const string PlaylistFolder = "Playlists";

    private static List<PlanPlaylist> PlanPlaylists(Preset preset, string target, List<PlanItem> items, List<ManifestEntry> manifest,
        DestinationSnapshot snap, Func<long, IReadOnlyList<Track>> playlistTracks, Func<long, string?>? playlistName, Func<long, string?>? playlistUid)
    {
        var result = new List<PlanPlaylist>();
        var existing = manifest.Where(e => e.Kind == EntryKind.Playlist).ToList();
        var owned = manifest.Select(e => SyncStore.DestKey(e.DestPath)).ToHashSet();
        var used = new HashSet<string>();

        // Where each master will be on the destination after this sync.
        var planned = items.Where(i => i.Action != PlanAction.Delete && i.Track != null)
            .ToDictionary(i => PathUtil.Key(i.Track!.Path), i => i.DestPath);

        if (preset.ExportPlaylists)
        {
            foreach (var id in preset.Selection.Playlists.Distinct())
            {
                var name = playlistName?.Invoke(id) ?? $"Playlist {id}";
                var tracks = playlistTracks(id);
                var uid = playlistUid?.Invoke(id);
                var key = PlaylistKey(id, uid);
                // Older manifests named playlists by this computer's own number; adopt such an entry and re-key it.
                var prev = existing.FirstOrDefault(e => e.MasterRelPath == key) ??
                           (key != PlaylistKey(id) ? existing.FirstOrDefault(e => e.MasterRelPath == PlaylistKey(id)) : null);
                var safe = PathNaming.Sanitize(name, 100);
                var baseRel = $"{PlaylistFolder}/{(safe.Length > 0 ? safe : "Playlist")}.m3u8";
                var rel = baseRel;
                for (int k = 2; used.Contains(SyncStore.DestKey(rel)) ||
                                (snap.Exists(rel) && !owned.Contains(SyncStore.DestKey(rel))); k++)
                    rel = baseRel[..^5] + $" ({k}).m3u8";
                used.Add(SyncStore.DestKey(rel));

                var hash = PlaylistHash(PlaylistContent(target, rel, tracks, planned));
                PlanAction action;
                if (prev == null) action = PlanAction.Add;
                else if (prev.MasterRelPath != key || !PathUtil.RelComparer.Equals(prev.DestPath, rel) || prev.ProfileHash != hash || snap.Size(prev.DestPath) != prev.OutSize)
                    action = PlanAction.Replace;
                else action = PlanAction.Unchanged;
                result.Add(new PlanPlaylist { Id = id, Key = key, Name = name, DestPath = rel, Tracks = tracks, Action = action, Existing = prev });
            }
        }

        var keep = result.Select(p => p.Existing).OfType<ManifestEntry>().ToHashSet();
        foreach (var e in existing.Where(e => !keep.Contains(e)))
            result.Add(new PlanPlaylist { Name = Path.GetFileNameWithoutExtension(e.DestPath), DestPath = e.DestPath, Action = PlanAction.Delete, Existing = e });
        return result;
    }

    /// <summary>The playlist's shared id when it has one (the same on every computer), else the old per-computer number.</summary>
    public static string PlaylistKey(long id, string? uid = null) => string.IsNullOrEmpty(uid) ? $"playlist:{id}" : $"playlist:{uid}";

    // ---------- JM21 player covers ----------

    public const string CoverFolder = ManifestFile.FolderName + "/covers";
    public const int CoverPx = 600;
    /// <summary>Manifest action for a cover whose picture couldn't be read: recorded so it isn't retried every sync.</summary>
    public const string CoverFailed = "cover-failed";

    public static string CoverKey(string albumUid) => $"album:{albumUid}";
    public static string CoverPath(string albumUid) => $"{CoverFolder}/{albumUid}.jpg";

    /// <summary>
    /// One cover per album that will be on the card: from the first song (in album order) with embedded art, else
    /// cover.jpg or similar in the album's folder. Covers of albums no longer on the card (or without art) go.
    /// </summary>
    private static List<PlanCover> PlanCovers(List<PlanItem> items, List<ManifestEntry> manifest, DestinationSnapshot snap)
    {
        var existing = manifest.Where(e => e.Kind == EntryKind.Cover).GroupBy(e => e.MasterRelPath).ToDictionary(g => g.Key, g => g.First());
        var result = new List<PlanCover>();
        var onCard = items.Where(i => i.Action != PlanAction.Delete && i.Track is { AlbumUid.Length: > 0 }).Select(i => i.Track!);
        foreach (var album in onCard.GroupBy(t => t.AlbumUid))
        {
            var songs = Grouping.SortTracks(album);
            Track? source = songs.FirstOrDefault(t => t.HasCover && t.CoverHash.Length > 0);
            string? folderArt = null;
            string hash;
            if (source != null) hash = $"{CoverPx}|embedded|{source.CoverHash}";
            else
            {
                folderArt = songs.DistinctBy(t => Path.GetDirectoryName(t.Path), StringComparer.OrdinalIgnoreCase)
                    .Select(t => CoverCache.FindFolderArt(t.Path)).FirstOrDefault(a => a != null);
                if (folderArt == null) continue; // no art: no cover (an old one is removed below)
                var fi = new FileInfo(folderArt);
                hash = $"{CoverPx}|folder|{PathUtil.Key(folderArt)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            }
            var dest = CoverPath(album.Key);
            existing.TryGetValue(CoverKey(album.Key), out var prev);
            PlanAction action;
            if (prev == null) action = PlanAction.Add;
            else if (prev.ProfileHash != hash || !PathUtil.RelComparer.Equals(prev.DestPath, dest)) action = PlanAction.Replace;
            else if (prev.Action != CoverFailed && snap.Size(prev.DestPath) != prev.OutSize) action = PlanAction.Repair;
            else action = PlanAction.Unchanged;
            result.Add(new PlanCover { AlbumUid = album.Key, DestPath = dest, Source = source, FolderArt = folderArt, Hash = hash, Action = action, Existing = prev });
        }
        var keep = result.Select(c => c.Existing).OfType<ManifestEntry>().ToHashSet();
        foreach (var e in existing.Values.Where(e => !keep.Contains(e)))
            result.Add(new PlanCover { AlbumUid = e.MasterRelPath["album:".Length..], DestPath = e.DestPath, Action = PlanAction.Delete, Existing = e });
        return result;
    }

    /// <summary>The .m3u8 text: paths relative to the playlist file, for tracks that are (or will be) on the destination.</summary>
    public static string PlaylistContent(string target, string playlistRel, IReadOnlyList<Track> tracks, IReadOnlyDictionary<string, string> destByMasterKey)
    {
        var playlistDir = Path.GetDirectoryName(Path.Combine(target, PathUtil.FromRelative(playlistRel)))!;
        var entries = tracks
            .Where(t => destByMasterKey.ContainsKey(PathUtil.Key(t.Path)))
            .Select(t => (Path.Combine(target, PathUtil.FromRelative(destByMasterKey[PathUtil.Key(t.Path)])), (Track?)t));
        return M3u8.Write(entries, playlistDir);
    }

    public static string PlaylistHash(string content) =>
        Convert.ToHexStringLower(System.IO.Hashing.XxHash64.Hash(System.Text.Encoding.UTF8.GetBytes(content)));

    /// <summary>Converted files: duration × typical FLAC bitrate for the target format. Copies: the master's size.</summary>
    public static long Estimate(Track t, FileDecision d)
    {
        if (d.Action == FileAction.Copy) return t.Size;
        double seconds = t.DurationMs / 1000.0;
        if (d.OutBitrate > 0) return (long)(seconds * d.OutBitrate * 1000 / 8.0) + 64 * 1024; // MP3/AAC: bit rate × time, plus art/tags
        const double flacRatio = 0.62; // typical FLAC compression of music
        double bytes = seconds * d.OutSampleRate * d.OutBitDepth * 2 / 8.0 * flacRatio;
        return (long)Math.Min(bytes, Math.Max(t.Size, 1)) + 64 * 1024; // never more than the source, plus room for art/tags
    }

    private static string WithSuffix(string rel, int n)
    {
        var dir = Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(rel);
        var ext = Path.GetExtension(rel);
        var file = $"{name} ({n}){ext}";
        return string.IsNullOrEmpty(dir) ? file : $"{dir}/{file}";
    }
}
