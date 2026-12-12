using System.Diagnostics;
using System.Threading.Channels;
using TorTunes.Core;
using TorTunes.Core.Audio;
using TorTunes.Core.Data;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public enum FileStatus { Started, Done, Failed, Skipped }

/// <summary>One line in the live progress list (SPEC §8).</summary>
public sealed record SyncFileEvent(PlanItem Item, FileStatus Status, string Activity, string? Error = null, long ActualSize = 0);

/// <summary>Remaining: estimated time left (null until there's enough to go on). BytesPerSecond: average write speed.</summary>
public sealed record SyncProgress(int Done, int Total, long BytesWritten, string? CurrentFile, SyncFileEvent? Event,
    TimeSpan? Remaining = null, double BytesPerSecond = 0);

public sealed record SyncResult(int Added, int Replaced, int TagUpdates, int Moved, int Repaired, int Deleted, int Failed,
    bool Cancelled, TimeSpan Duration, string LogPath, int Playlists = 0, int Covers = 0, int FavoritesFromCard = 0)
{
    public string Summary =>
        Cancelled ? $"Cancelled. {Done} files done{(Failed > 0 ? $", {Failed} failed" : "")}." :
        $"{Added} added, {Replaced} replaced, {TagUpdates} tags updated, {Moved} moved, {Repaired} repaired, {Deleted} deleted" +
        (Playlists > 0 ? $", {Playlists} playlist{(Playlists == 1 ? "" : "s")} updated" : "") +
        (Covers > 0 ? $", {Covers} cover{(Covers == 1 ? "" : "s")} updated" : "") +
        (FavoritesFromCard > 0 ? $", {FavoritesFromCard} favorite{(FavoritesFromCard == 1 ? "" : "s")} from TorTunes on your device" : "") +
        (Failed > 0 ? $", {Failed} failed" : "") + $" in {Duration:mm\\:ss}.";

    public int Done => Added + Replaced + TagUpdates + Moved + Repaired + Deleted;
}

/// <summary>
/// Carries out a <see cref="SyncPlan"/>. Safety rules (SPEC §7.4):
/// only deletes files in its own manifest and inside the target folder; writes to a temp file then renames;
/// updates the manifest after every file; converts in parallel but writes to the destination one file at a time;
/// cancel stops after the current file. Masters are only ever read.
/// </summary>
public sealed class SyncEngine
{
    public const string TempPrefix = ".tortunes-tmp-";

    private readonly SyncStore _store;
    private readonly Converter _converter;
    private readonly string _workDir;
    private readonly string _logDir;

    public int MaxParallelConversions { get; set; } = Math.Max(1, Environment.ProcessorCount - 1);
    public TimeSpan ManifestFlushInterval { get; set; } = TimeSpan.FromSeconds(30);

    public SyncEngine(SyncStore store, Converter converter, string? workDir = null, string? logDir = null)
    {
        _store = store;
        _converter = converter;
        _workDir = workDir ?? Path.Combine(Path.GetTempPath(), "TorTunes", "sync-work");
        _logDir = logDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TorTunes", "logs");
    }

    private sealed class WriteJob
    {
        public required PlanItem Item { get; init; }
        /// <summary>File to copy to the destination (a prepared temp file, or the master for plain copies).</summary>
        public string? Source { get; init; }
        public bool SourceIsTemp { get; init; }
        public Exception? Error { get; init; }
    }

    public async Task<SyncResult> RunAsync(SyncPlan plan, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var preset = plan.Preset;
        var target = plan.TargetDir;
        Directory.CreateDirectory(target);
        var work = Path.Combine(_workDir, preset.Id + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);

        Directory.CreateDirectory(_logDir);
        var logPath = Path.Combine(_logDir, $"sync-{SafeName(preset.Name)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        using var log = new StreamWriter(logPath) { AutoFlush = true };
        var runId = _store.StartRun(preset.Id, logPath);
        var logLock = new Lock();
        void Log(string s) { lock (logLock) log.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}"); } // waveforms log from other threads
        Log($"Sync \"{preset.Name}\" → {target}");
        Log($"Plan: {plan.Count(PlanAction.Add)} add, {plan.Count(PlanAction.Replace)} replace, {plan.Count(PlanAction.UpdateTags)} tags, " +
            $"{plan.Count(PlanAction.Move)} move, {plan.Count(PlanAction.Repair)} repair, {plan.Count(PlanAction.Delete)} delete");

        // Live manifest, keyed by destination path.
        var manifest = plan.Manifest.ToDictionary(e => SyncStore.DestKey(e.DestPath));
        var lastFlush = Stopwatch.StartNew();
        void FlushManifestIfDue(bool force = false)
        {
            if (!force && lastFlush.Elapsed < ManifestFlushInterval) return;
            try { ManifestFile.WriteFull(target, preset, manifest.Values); } catch (Exception ex) { Log($"! Could not write manifest: {ex.Message}"); }
            lastFlush.Restart();
        }

        int added = 0, replaced = 0, tags = 0, moved = 0, repaired = 0, deleted = 0, failed = 0, playlistsDone = 0, coversDone = 0;
        long bytes = 0;
        var todo = plan.Items.Where(i => i.Action != PlanAction.Unchanged).ToList();
        int total = todo.Count, done = 0;
        SyncEta? eta = null; // time left, once files are being written
        void Report(SyncFileEvent? e, string? current = null) =>
            progress?.Report(new SyncProgress(e?.Status is FileStatus.Done or FileStatus.Failed ? done + 1 : done, total, bytes, current, e,
                eta?.Remaining, eta?.BytesPerSecond ?? 0));
        bool cancelled = false;
        int favoritesFromCard = 0;
        bool favoritesFileBroken = false;

        try
        {
            CleanupTempFiles(target, Log);
            var player = preset.WritePlayerFiles; // steps for the JM21 player files (SPEC §7.6)

            // Favorites hearted on the JM21 come back first (the one thing that does), so the end can write the merge.
            if (player) favoritesFromCard = MergeCardFavorites(target, Log, out favoritesFileBroken);

            // Waveforms for the player, in the background alongside everything else (they only read masters).
            var waveformTask = player ? Task.Run(() => CalculateWaveformsAsync(plan, Log, ct), CancellationToken.None) : Task.CompletedTask;

            // 1. Deletes first: frees space before anything is written.
            foreach (var item in todo.Where(i => i.Action == PlanAction.Delete))
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                Report(new SyncFileEvent(item, FileStatus.Started, "Deleting"), item.DestPath);
                try
                {
                    DeleteOwned(preset.Id, target, item.Existing!, manifest);
                    deleted++;
                    Log($"- {item.DestPath} ({item.Reason})");
                    Report(new SyncFileEvent(item, FileStatus.Done, "Deleted"));
                }
                catch (Exception ex)
                {
                    failed++;
                    Log($"! Delete {item.DestPath}: {ex.Message}");
                    Report(new SyncFileEvent(item, FileStatus.Failed, "Deleting", ex.Message));
                }
                done++;
                FlushManifestIfDue();
            }

            // 2. Pure moves (rename on the destination, no rewrite).
            foreach (var item in todo.Where(i => i.Action == PlanAction.Move))
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                Report(new SyncFileEvent(item, FileStatus.Started, "Moving"), item.DestPath);
                try
                {
                    var from = SafeFull(target, item.Existing!.DestPath);
                    var to = SafeFull(target, item.DestPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(from, to);
                    var entry = item.Existing.Clone();
                    entry.DestPath = item.DestPath;
                    entry.SyncedAt = DateTime.UtcNow;
                    Commit(preset.Id, target, manifest, entry, oldDestPath: item.Existing.DestPath);
                    RemoveEmptyFolders(target, Path.GetDirectoryName(from)!);
                    moved++;
                    Log($"> {item.Existing.DestPath} → {item.DestPath}");
                    Report(new SyncFileEvent(item, FileStatus.Done, "Moved"));
                }
                catch (Exception ex)
                {
                    failed++;
                    Log($"! Move {item.DestPath}: {ex.Message}");
                    Report(new SyncFileEvent(item, FileStatus.Failed, "Moving", ex.Message));
                }
                done++;
                FlushManifestIfDue();
            }

            var writes = todo.Where(i => i.WritesFile).ToList();

            // 3. Tag-only updates, before any converting or copying starts: they're quick (edited in place on the
            //    card), so the card's songs show the right tags early even if a long sync is stopped part way.
            foreach (var item in writes.Where(i => i.Action == PlanAction.UpdateTags))
            {
                if (cancelled || (cancelled = ct.IsCancellationRequested)) break;
                var activity = Activity(item);
                Report(new SyncFileEvent(item, FileStatus.Started, activity), item.DestPath);
                try
                {
                    var size = UpdateTagsInPlace(item, target, manifest, preset);
                    tags++;
                    Log($"+ {item.DestPath} [{activity}] ({size:N0} bytes){(item.Reason.Length > 0 ? " — " + item.Reason : "")}");
                    Report(new SyncFileEvent(item, FileStatus.Done, activity, ActualSize: size));
                }
                catch (Exception ex)
                {
                    failed++;
                    Log($"! {item.DestPath}: {ex.Message}");
                    lock (logLock) log.WriteLine($"    {ex.GetType().Name} {ex.StackTrace?.Replace("\n", "\n    ")}");
                    Report(new SyncFileEvent(item, FileStatus.Failed, activity, ex.Message));
                }
                done++;
                FlushManifestIfDue();
            }
            writes.RemoveAll(i => i.Action == PlanAction.UpdateTags);

            // Time left is only estimated from here on: tag edits are slow per file on a card but move almost no
            // data, so timing them made the copying ahead look like it would take hours.
            eta = new SyncEta(writes.Sum(EtaBytes));
            eta.Start();

            // 4. Everything else that writes a file: prepare in parallel (convert / retag in the temp folder), write one at a time.
            if (!cancelled && writes.Count > 0)
            {
                var channel = Channel.CreateBounded<WriteJob>(new BoundedChannelOptions(Math.Max(2, MaxParallelConversions * 2)) { SingleReader = true });
                using var prepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

                var producer = Task.Run(async () =>
                {
                    try
                    {
                        await Parallel.ForEachAsync(writes, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelConversions, CancellationToken = prepCts.Token },
                            async (item, token) =>
                            {
                                WriteJob job;
                                try { job = await PrepareAsync(item, work, preset, target, token); }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { job = new WriteJob { Item = item, Error = ex }; }
                                await channel.Writer.WriteAsync(job, token);
                            });
                    }
                    catch (OperationCanceledException) { }
                    finally { channel.Writer.TryComplete(); }
                });

                // Writer: sequential, checks for cancel between files only.
                await foreach (var job in channel.Reader.ReadAllAsync(CancellationToken.None))
                {
                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        if (job.SourceIsTemp && job.Source != null) TryDelete(job.Source);
                        prepCts.Cancel();
                        continue;
                    }
                    var item = job.Item;
                    var activity = Activity(item);
                    Report(new SyncFileEvent(item, FileStatus.Started, activity), item.DestPath);
                    try
                    {
                        if (job.Error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(job.Error).Throw();
                        long size;
                        if (item.Action == PlanAction.UpdateTags)
                        {
                            size = UpdateTagsInPlace(item, target, manifest, preset);
                            eta.FileDone(EtaBytes(item), EtaBytes(item));
                        }
                        else
                        {
                            size = WriteToDestination(job, target, manifest, preset);
                            bytes += size;
                            eta.FileDone(item.EstimatedSize, size);
                        }
                        switch (item.Action)
                        {
                            case PlanAction.Add: added++; break;
                            case PlanAction.Replace: replaced++; break;
                            case PlanAction.Repair: repaired++; break;
                            case PlanAction.UpdateTags: tags++; break;
                        }
                        Log($"+ {item.DestPath} [{activity}] ({size:N0} bytes){(item.Reason.Length > 0 ? " — " + item.Reason : "")}");
                        Report(new SyncFileEvent(item, FileStatus.Done, activity, ActualSize: size));
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Log($"! {item.DestPath}: {ex.Message}");
                        eta.FileSkipped(EtaBytes(item));
                        lock (logLock) log.WriteLine($"    {ex.GetType().Name} {ex.StackTrace?.Replace("\n", "\n    ")}");
                        Report(new SyncFileEvent(item, FileStatus.Failed, activity, ex.Message));
                    }
                    finally
                    {
                        if (job.SourceIsTemp && job.Source != null) TryDelete(job.Source);
                    }
                    done++;
                    FlushManifestIfDue();
                }
                await producer;
            }

            if (ct.IsCancellationRequested) cancelled = true;

            // 5. Playlists, built from what actually ended up on the destination.
            if (!cancelled)
                playlistsDone = SyncPlaylists(plan, manifest, ref failed, Log);

            // 6. Album covers for the player.
            if (player && !cancelled && !(cancelled = ct.IsCancellationRequested))
                coversDone = SyncCovers(plan, manifest, ref failed, Log, ct);

            await waveformTask;

            // 7. All favorites back to the card (also after a cancel: they don't depend on the songs).
            if (player && !favoritesFileBroken) WriteCardFavorites(target, Log);

            // 8. library.json last, from what is actually on the card, so the player never sees a half-finished sync.
            if (player && !cancelled && !(cancelled = ct.IsCancellationRequested))
                failed += WriteLibrary(plan, manifest, Log) ? 0 : 1;
        }
        finally
        {
            FlushManifestIfDue(force: true);
            try { Directory.Delete(work, recursive: true); } catch { }
        }

        var result = new SyncResult(added, replaced, tags, moved, repaired, deleted, failed, cancelled, sw.Elapsed, logPath, playlistsDone, coversDone, favoritesFromCard);
        Log(result.Summary);
        _store.FinishRun(runId, result.Summary, cancelled, failed);
        Report(null);
        return result;
    }

    /// <summary>Writes, updates and removes exported .m3u8 files. Same safety rules as tracks.</summary>
    private int SyncPlaylists(SyncPlan plan, Dictionary<string, ManifestEntry> manifest, ref int failed, Action<string> log)
    {
        var target = plan.TargetDir;
        var destByMaster = manifest.Values.Where(e => e.Kind == EntryKind.Track && e.MasterKey.Length > 0)
            .GroupBy(e => e.MasterKey).ToDictionary(g => g.Key, g => g.First().DestPath);
        int changed = 0;

        foreach (var p in plan.Playlists)
        {
            try
            {
                if (p.Action == PlanAction.Delete)
                {
                    DeleteOwned(plan.Preset.Id, target, p.Existing!, manifest);
                    log($"- {p.DestPath} (playlist no longer selected)");
                    changed++;
                    continue;
                }

                var content = SyncPlanner.PlaylistContent(target, p.DestPath, p.Tracks, destByMaster);
                var hash = SyncPlanner.PlaylistHash(content);
                var final = SafeFull(target, p.DestPath);
                var key = SyncStore.DestKey(p.DestPath);
                var prev = p.Existing;
                if (prev != null && prev.MasterRelPath == p.Key && SyncStore.DestKey(prev.DestPath) == key && prev.ProfileHash == hash &&
                    File.Exists(final) && new FileInfo(final).Length == prev.OutSize)
                    continue;
                if (File.Exists(final) && !manifest.ContainsKey(key))
                    throw new IOException($"\"{p.DestPath}\" already exists and wasn't created by TorTunes; it was left alone.");

                Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                var tmp = Path.Combine(Path.GetDirectoryName(final)!, TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".m3u8");
                File.WriteAllText(tmp, content, new System.Text.UTF8Encoding(false));
                var entry = new ManifestEntry
                {
                    Kind = EntryKind.Playlist, DestPath = p.DestPath, MasterRelPath = p.Key.Length > 0 ? p.Key : SyncPlanner.PlaylistKey(p.Id),
                    ProfileHash = hash, Action = "playlist", OutCodec = "M3U8", OutSize = new FileInfo(tmp).Length, SyncedAt = DateTime.UtcNow,
                };
                ManifestFile.Begin(target, entry);
                File.Move(tmp, final, overwrite: true);
                var old = prev != null && SyncStore.DestKey(prev.DestPath) != key ? prev.DestPath : null;
                Commit(plan.Preset.Id, target, manifest, entry, old);
                if (old != null)
                {
                    var oldFull = SafeFull(target, old);
                    if (File.Exists(oldFull)) File.Delete(oldFull);
                }
                log($"+ {p.DestPath} [playlist, {p.Tracks.Count} songs]");
                changed++;
            }
            catch (Exception ex)
            {
                failed++;
                log($"! {p.DestPath}: {ex.Message}");
            }
        }
        return changed;
    }

    /// <summary>
    /// Reads the card's favorites.json and merges it into the database (newer change wins, tie: desktop). Returns how
    /// many favorites the card changed. A missing file is fine; a broken one is logged and left alone (never fatal).
    /// </summary>
    private int MergeCardFavorites(string target, Action<string> log, out bool broken)
    {
        broken = false;
        try
        {
            var card = PlayerFiles.ReadFavorites(target);
            if (!card.Exists) return 0;
            if (card.Error != null)
            {
                broken = true;
                log($"! {PlayerFiles.FavoritesName} couldn't be read ({card.Error}); it was left as it is and favorites weren't synced");
                return 0;
            }
            var n = new FavoritesRepository(_store.Db).MergeFrom(card.Items);
            log($"{n} favorite{(n == 1 ? "" : "s")} from TorTunes on your device");
            return n;
        }
        catch (Exception ex)
        {
            broken = true;
            log($"! Favorites from TorTunes on your device: {ex.Message}");
            return 0;
        }
    }

    /// <summary>Writes all the library's favorites to the card's favorites.json (temp file + rename). Never fatal.</summary>
    private void WriteCardFavorites(string target, Action<string> log)
    {
        try
        {
            var all = new FavoritesRepository(_store.Db).GetAll();
            PlayerFiles.WriteFavorites(target, all);
            log($"Wrote {PlayerFiles.FavoritesName} ({all.Count(i => i.Favorite)} favorites)");
        }
        catch (Exception ex) { log($"! Could not write {PlayerFiles.FavoritesName}: {ex.Message}"); }
    }

    /// <summary>Builds and writes library.json (temp file + rename) from the live manifest. False if it couldn't be written.</summary>
    private bool WriteLibrary(SyncPlan plan, Dictionary<string, ManifestEntry> manifest, Action<string> log)
    {
        try
        {
            var byMaster = plan.Items.Where(i => i.Track != null).Select(i => i.Track!)
                .GroupBy(t => PathUtil.Key(t.Path)).ToDictionary(g => g.Key, g => g.First());
            var waveforms = new WaveformRepository(_store.Db).GetMany(byMaster.Values.Select(t => t.AudioHash));
            var repo = new PlaylistRepository(_store.Db);
            var all = repo.GetAll().ToDictionary(p => p.Id);
            var playlists = plan.Preset.Selection.Playlists.Distinct().Where(all.ContainsKey)
                .Select(id => new PlayerFiles.PlaylistInfo(all[id].Uid, all[id].Name, repo.GetTrackIds(id))).ToList();
            var doc = PlayerFiles.BuildLibrary(plan.Preset.Name, manifest.Values, byMaster, waveforms, playlists, DateTime.UtcNow);
            PlayerFiles.WriteLibrary(plan.TargetDir, doc);
            log($"Wrote {PlayerFiles.LibraryName}: {doc.Tracks.Count} songs, {doc.Albums.Count} albums, {doc.Artists.Count} artists, " +
                $"{doc.Albums.Count(a => a.Cover != null)} covers, {doc.Playlists.Count} playlists");
            return true;
        }
        catch (Exception ex)
        {
            log($"! Could not write {PlayerFiles.LibraryName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Writes, replaces and removes the player's album covers (JM21 step 5). Same safety rules as songs: temp file then
    /// rename, manifest updated after each, only our own files deleted. A picture that can't be read is logged and
    /// recorded as failed (no file), so it isn't retried until the art changes.
    /// </summary>
    private int SyncCovers(SyncPlan plan, Dictionary<string, ManifestEntry> manifest, ref int failed, Action<string> log, CancellationToken ct)
    {
        var target = plan.TargetDir;
        int changed = 0;
        foreach (var c in plan.Covers.Where(c => c.Action != PlanAction.Unchanged))
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                if (c.Action == PlanAction.Delete)
                {
                    DeleteOwned(plan.Preset.Id, target, c.Existing!, manifest);
                    log($"- {c.DestPath} (album no longer on the card)");
                    changed++;
                    continue;
                }
                var final = SafeFull(target, c.DestPath);
                var key = SyncStore.DestKey(c.DestPath);
                if (File.Exists(final) && !manifest.ContainsKey(key))
                    throw new IOException($"\"{c.DestPath}\" already exists and wasn't created by TorTunes; it was left alone.");

                var now = DateTime.UtcNow;
                var entry = new ManifestEntry
                {
                    Kind = EntryKind.Cover, DestPath = c.DestPath, MasterRelPath = SyncPlanner.CoverKey(c.AlbumUid),
                    ProfileHash = c.Hash, Action = "cover", OutCodec = "JPEG", SyncedAt = now,
                    FirstSyncedAt = c.Existing?.FirstSyncedAt is { } f && f != default ? f : now,
                };
                byte[] jpg;
                try
                {
                    var art = c.Source != null ? TagReader.ReadCover(c.Source.Path) : File.ReadAllBytes(c.FolderArt!);
                    if (art == null || art.Length == 0) throw new InvalidDataException("no picture found");
                    jpg = ImageTools.SquareJpeg(art, SyncPlanner.CoverPx);
                }
                catch (Exception ex) when (ex is not IOException) // a broken picture; a locked or missing file is a real failure
                {
                    log($"! Cover for {c.Source?.RelPath ?? c.FolderArt}: {ex.Message} (skipped until the art changes)");
                    if (File.Exists(final)) File.Delete(final); // ours (checked above): don't leave an outdated cover
                    entry.Action = SyncPlanner.CoverFailed;
                    entry.OutSize = 0;
                    Commit(plan.Preset.Id, target, manifest, entry, c.Existing?.DestPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(final)!);
                var tmp = Path.Combine(Path.GetDirectoryName(final)!, TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".jpg");
                File.WriteAllBytes(tmp, jpg);
                entry.OutSize = jpg.Length;
                ManifestFile.Begin(target, entry);
                File.Move(tmp, final, overwrite: true);
                var old = c.Existing != null && SyncStore.DestKey(c.Existing.DestPath) != key ? c.Existing.DestPath : null;
                Commit(plan.Preset.Id, target, manifest, entry, old);
                if (old != null && File.Exists(SafeFull(target, old))) File.Delete(SafeFull(target, old));
                changed++;
            }
            catch (Exception ex)
            {
                failed++;
                log($"! {c.DestPath}: {ex.Message}");
            }
        }
        if (changed > 0) log($"Covers: {changed} written or removed");
        return changed;
    }

    /// <summary>
    /// Works out waveforms for songs that will be on the card and don't have one yet (JM21 step 4). Keyed by audio
    /// hash, so tag edits never trigger this. A song that fails gets an empty waveform and a log line; this never
    /// fails the sync. Stops when the sync is cancelled.
    /// </summary>
    private async Task CalculateWaveformsAsync(SyncPlan plan, Action<string> log, CancellationToken ct)
    {
        try
        {
            var repo = new WaveformRepository(_store.Db);
            var songs = plan.Items.Where(i => i.Action != PlanAction.Delete && i.Track is { AudioHash.Length: > 0 })
                .Select(i => i.Track!).DistinctBy(t => t.AudioHash).ToList();
            var known = repo.Known(songs.Select(t => t.AudioHash));
            var todo = songs.Where(t => !known.Contains(t.AudioHash)).ToList();
            if (todo.Count == 0) return;
            log($"Waveforms: working out {todo.Count}");
            int ok = 0, bad = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, MaxParallelConversions / 2), CancellationToken = stop.Token },
                async (t, token) =>
                {
                    byte[] data;
                    try { data = await Waveform.ComputeAsync(_converter.FfmpegPath, t.Path, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (System.ComponentModel.Win32Exception ex)
                    {
                        // ffmpeg itself couldn't start: not this song's fault, so don't store an empty one. Try next sync.
                        log($"! Waveforms skipped: couldn't run ffmpeg ({ex.Message})");
                        stop.Cancel();
                        return;
                    }
                    catch (Exception ex)
                    {
                        log($"! Waveform for {t.RelPath}: {ex.Message}");
                        data = [];
                        Interlocked.Increment(ref bad);
                    }
                    repo.Set(t.AudioHash, data);
                    if (data.Length > 0) Interlocked.Increment(ref ok);
                });
            log($"Waveforms: {ok} done{(bad > 0 ? $", {bad} couldn't be read" : "")}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log($"! Waveforms: {ex.Message}"); }
    }

    private static string Activity(PlanItem item) => item.Action switch
    {
        PlanAction.UpdateTags => "Updating tags",
        _ when item.Decision?.Action == FileAction.Convert =>
            $"Converting {item.Track!.FormatLabel} → {item.Decision.Label}",
        PlanAction.Repair => "Repairing",
        _ => "Copying",
    };

    /// <summary>Gets the file that will be written ready: converted, or retagged, in the local temp folder.</summary>
    private async Task<WriteJob> PrepareAsync(PlanItem item, string work, Preset preset, string target, CancellationToken ct)
    {
        var t = item.Track!;
        var d = item.Decision!;
        var tmp = Path.Combine(work, Guid.NewGuid().ToString("N") + d.OutExtension);

        // Tag-only: nothing to prepare. The writer edits the copy on the destination in place (UpdateTagsInPlace).
        if (item.Action == PlanAction.UpdateTags)
            return new WriteJob { Item = item };

        var coverPx = d.EffectiveCoverPx(preset.CoverMode, preset.CoverMaxPx); // 0 = keep the art as it is
        if (d.Action == FileAction.Copy)
        {
            if (coverPx == 0) return new WriteJob { Item = item, Source = t.Path };
            File.Copy(t.Path, tmp);
            File.SetAttributes(tmp, FileAttributes.Normal);
            Converter.ResizeCover(tmp, coverPx);
            return new WriteJob { Item = item, Source = tmp, SourceIsTemp = true };
        }

        await _converter.ConvertAsync(t.Path, tmp, d, ct);
        Converter.WriteTagsFromMaster(t.Path, tmp, coverPx == 0 ? CoverMode.KeepAsIs : CoverMode.Resize, coverPx);
        return new WriteJob { Item = item, Source = tmp, SourceIsTemp = true };
    }

    /// <summary>What a tag-only update counts as for the time-left estimate: a small edit, not a whole file.</summary>
    private const long TagUpdateEtaBytes = 256 * 1024;

    private static long EtaBytes(PlanItem item) => item.Action == PlanAction.UpdateTags ? TagUpdateEtaBytes : item.EstimatedSize;

    /// <summary>
    /// Tag-only update: rewrites the tags of the existing copy directly on the destination instead of writing the
    /// whole file again (CLAUDE.md rule 3's one exception). Safety net: the manifest entry is first marked
    /// <see cref="ManifestEntry.EditingSize"/>, so if the edit is cut short the next sync re-creates the copy.
    /// A new name (title or track number changed) is recorded under both names before the rename, so a stop
    /// at any point leaves only files the manifest knows about. Returns the copy's new size.
    /// </summary>
    private long UpdateTagsInPlace(PlanItem item, string target, Dictionary<string, ManifestEntry> manifest, Preset preset)
    {
        var t = item.Track!;
        var old = item.Existing!;
        var oldFull = SafeFull(target, old.DestPath);
        if (!File.Exists(oldFull)) throw new FileNotFoundException($"\"{old.DestPath}\" is missing on the destination.");

        var final = SafeFull(target, item.DestPath);
        if (item.PathChanged && File.Exists(final) && !manifest.ContainsKey(SyncStore.DestKey(item.DestPath)))
            throw new IOException($"\"{item.DestPath}\" already exists and wasn't created by TorTunes; it was left alone.");

        // 1. Mark the copy as being edited, then edit it.
        var editing = old.Clone();
        editing.OutSize = ManifestEntry.EditingSize;
        Commit(preset.Id, target, manifest, editing, oldDestPath: null);

        var attrs = File.GetAttributes(oldFull);
        if (attrs.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(oldFull, attrs & ~FileAttributes.ReadOnly);
        var coverPx = item.Decision!.EffectiveCoverPx(preset.CoverMode, preset.CoverMaxPx);
        Converter.WriteTagsFromMaster(t.Path, oldFull, coverPx == 0 ? CoverMode.KeepAsIs : CoverMode.Resize, coverPx);

        // 2. Edit finished: record the real size and the new tag hash.
        var entry = old.Clone();
        entry.MasterRelPath = t.RelPath;
        entry.MasterKey = PathUtil.Key(t.Path);
        entry.MasterAudioHash = t.AudioHash;
        entry.MasterTagHash = t.TagHash;
        entry.ProfileHash = item.Signature;
        entry.OutSize = new FileInfo(oldFull).Length;
        entry.SyncedAt = DateTime.UtcNow;
        Commit(preset.Id, target, manifest, entry, oldDestPath: null);
        if (!item.PathChanged) return entry.OutSize;

        // 3. New name: own both names, rename, then drop the old name.
        var renamed = entry.Clone();
        renamed.DestPath = item.DestPath;
        Commit(preset.Id, target, manifest, renamed, oldDestPath: null);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(oldFull, final, overwrite: true);
        Commit(preset.Id, target, manifest, renamed, oldDestPath: old.DestPath);
        RemoveEmptyFolders(target, Path.GetDirectoryName(oldFull)!);
        return renamed.OutSize;
    }

    /// <summary>Copies to a temp name on the destination, renames into place, then records it in the manifest.</summary>
    private long WriteToDestination(WriteJob job, string target, Dictionary<string, ManifestEntry> manifest, Preset preset)
    {
        var item = job.Item;
        var final = SafeFull(target, item.DestPath);
        var finalKey = SyncStore.DestKey(item.DestPath);

        // Never overwrite a file we didn't create.
        if (File.Exists(final) && !manifest.ContainsKey(finalKey))
            throw new IOException($"\"{item.DestPath}\" already exists and wasn't created by TorTunes; it was left alone.");

        var dir = Path.GetDirectoryName(final)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(final));
        try
        {
            using (var src = new FileStream(job.Source!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
            using (var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            {
                src.CopyTo(dst, 1 << 20);
                dst.Flush(flushToDisk: true);
            }
            var size = new FileInfo(tmp).Length;
            var t = item.Track!;
            var d = item.Decision!;
            var now = DateTime.UtcNow;
            // Re-encodes and repairs keep the time the song first came onto the card; only a real add starts it.
            var firstSynced = item.Existing is { } prev ? (prev.FirstSyncedAt == default ? prev.SyncedAt : prev.FirstSyncedAt) : now;
            var entry = new ManifestEntry
            {
                Kind = EntryKind.Track,
                DestPath = item.DestPath,
                MasterRelPath = t.RelPath,
                MasterKey = PathUtil.Key(t.Path),
                MasterAudioHash = t.AudioHash,
                MasterTagHash = t.TagHash,
                ProfileHash = item.Signature,
                Action = d.Action == FileAction.Convert ? "converted" : "copied",
                OutCodec = d.OutCodec.ToString().ToUpperInvariant(),
                OutBitDepth = d.OutBitDepth,
                OutSampleRate = d.OutSampleRate,
                OutSize = size,
                SyncedAt = now,
                FirstSyncedAt = firstSynced,
            };
            ManifestFile.Begin(target, entry);
            File.Move(tmp, final, overwrite: true);
            var old = item.Existing != null && item.PathChanged ? item.Existing.DestPath : null;
            Commit(preset.Id, target, manifest, entry, old);
            if (old != null)
            {
                var oldFull = SafeFull(target, old);
                if (File.Exists(oldFull)) File.Delete(oldFull);
                RemoveEmptyFolders(target, Path.GetDirectoryName(oldFull)!);
            }
            return size;
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private void Commit(string presetId, string target, Dictionary<string, ManifestEntry> manifest, ManifestEntry entry, string? oldDestPath)
    {
        if (oldDestPath != null && SyncStore.DestKey(oldDestPath) != SyncStore.DestKey(entry.DestPath))
        {
            manifest.Remove(SyncStore.DestKey(oldDestPath));
            _store.Remove(presetId, oldDestPath);
            ManifestFile.Remove(target, oldDestPath);
        }
        manifest[SyncStore.DestKey(entry.DestPath)] = entry;
        _store.Upsert(presetId, entry);
        ManifestFile.Set(target, entry);
    }


    /// <summary>Deletes a file only if it's in the manifest and inside the target folder.</summary>
    private void DeleteOwned(string presetId, string target, ManifestEntry e, Dictionary<string, ManifestEntry> manifest)
    {
        var key = SyncStore.DestKey(e.DestPath);
        if (!manifest.ContainsKey(key)) throw new InvalidOperationException("Refusing to delete a file that isn't in the manifest.");
        var full = SafeFull(target, e.DestPath);
        if (File.Exists(full)) File.Delete(full);
        manifest.Remove(key);
        _store.Remove(presetId, e.DestPath);
        ManifestFile.Remove(target, e.DestPath);
        RemoveEmptyFolders(target, Path.GetDirectoryName(full)!);
    }

    /// <summary>Resolves a manifest path and makes sure it can't escape the target folder.</summary>
    public static string SafeFull(string target, string rel)
    {
        var full = Path.GetFullPath(Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathUtil.IsSameOrInside(full, target) || PathUtil.Key(full) == PathUtil.Key(target))
            throw new InvalidOperationException($"Path \"{rel}\" is outside the target folder.");
        return full;
    }

    /// <summary>Removes empty folders from <paramref name="dir"/> upwards, stopping at (and keeping) the target folder.</summary>
    public static void RemoveEmptyFolders(string target, string dir)
    {
        var targetKey = PathUtil.Key(target);
        var d = PathUtil.Normalize(dir);
        while (PathUtil.IsSameOrInside(d, target) && PathUtil.Key(d) != targetKey)
        {
            if (!Directory.Exists(d) || Directory.EnumerateFileSystemEntries(d).Any()) break;
            try { Directory.Delete(d); } catch (IOException) { break; }
            d = Path.GetDirectoryName(d)!;
        }
    }

    /// <summary>Deletes leftovers from an interrupted sync: only files with our temp prefix, only inside the target.</summary>
    private static void CleanupTempFiles(string target, Action<string> log)
    {
        foreach (var f in Directory.EnumerateFiles(target, TempPrefix + "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            try { File.Delete(f); log($"Removed leftover temp file {Path.GetRelativePath(target, f)}"); }
            catch (IOException) { }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));

}
