using System.Text.Json;
using TorTunes.Core;
using TorTunes.Core.Models;
using TorTunes.Shared;
using TorTunes.Sync;
using TorTunes.Sync.Models;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>
/// The device page: what is on the device, the selection tree, preset settings, the one-click Sync with its preview, progress and logs.
/// The steps are the shared ones (<see cref="SyncOperations"/>, <see cref="SyncService"/>); this only carries them to the app.
/// Sync writes to the device the preset points at, only when the person presses Sync (after the preview, unless it is turned off).
/// </summary>
public static class SyncMethods
{
    /// <summary>The menus of the rule editor: what each part of a rule can be, with the words to show.</summary>
    private static readonly object RuleChoices = new
    {
        lossless = ConversionRule.LosslessFormats.Select(c => new { value = c.ToString(), text = ConversionRule.FormatName(c) }).ToList(),
        lossy = ConversionRule.LossyFormats.Select(c => new { value = c.ToString(), text = ConversionRule.FormatName(c) }).ToList(),
        whens = new[] { RuleWhen.UpTo, RuleWhen.Above, RuleWhen.Any }.Select(w => new { value = w.ToString(), text = ConversionRule.WhenText(w) }).ToList(),
        outFormats = new[] { OutputFormat.Flac, OutputFormat.Alac, OutputFormat.Mp3, OutputFormat.Aac }.Select(f => new { value = f.ToString(), text = f.Label() }).ToList(),
        bitDepths = ConversionRule.BitDepthChoices.ToList(),
        sampleRates = ConversionRule.SampleRateChoices.ToList(),
        bitrates = ConversionRule.BitrateChoices.ToList(),
        covers = ConversionRule.CoverChoices.Select(c => new { value = c, text = ConversionRule.CoverText(c) }).ToList(),
    };

    private sealed class Dialogs(Bridge bridge, SyncMethodsState state) : ISyncDialogs
    {
        public Task ShowNotEnoughSpaceAsync(string need)
        {
            bridge.Emit("notice", new { kind = "error", message = $"This sync needs about {need} more than the device has free. Untick some music, lower the conversion limits, or free up space on the device.", title = "Not enough space" });
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmPreviewAsync(SyncPlan plan)
        {
            state.Pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bridge.Emit("sync.preview", Preview(plan));
            return state.Pending.Task;
        }
    }

    private sealed class SyncMethodsState
    {
        public TaskCompletionSource<bool>? Pending;
        public readonly Dictionary<string, SelectionTree> Trees = [];
        public readonly Dictionary<string, DestinationSnapshot?> Snapshots = [];
    }

    private static string Conv(PlanItem i) => i.Decision?.Action == FileAction.Convert && i.Track != null ? $"  ·  {i.Track.FormatLabel} → {i.Decision.Label}" : "";

    private static object Preview(SyncPlan plan)
    {
        var net = plan.NetChange;
        object Section(string title, IEnumerable<PlanItem> items, Func<PlanItem, string> line)
        {
            var list = items.ToList();
            return new { title, count = list.Count, lines = list.Take(200).Select(line).ToList() };
        }
        var sections = new[]
        {
            Section("Add", plan.Of(PlanAction.Add), i => i.DestPath + Conv(i)),
            Section("Update (audio or conversion changed)", plan.Items.Where(i => i.Action is PlanAction.Replace or PlanAction.Repair), i => $"{i.DestPath}  ·  {i.Reason}{Conv(i)}"),
            Section("Edits", plan.Of(PlanAction.UpdateTags), i => i.PathChanged ? $"{i.Existing!.DestPath} → {i.DestPath}" : i.DestPath),
            Section("Rename", plan.Of(PlanAction.Move), i => $"{i.Existing!.DestPath} → {i.DestPath}"),
            Section("Delete from the device", plan.Of(PlanAction.Delete), i => $"{i.DestPath}  ·  {i.Reason}"),
        }.Where(s => ((dynamic)s).count > 0).ToList();
        return new
        {
            presetId = plan.Preset.Id, title = $"Sync \"{plan.Preset.Name}\"?",
            summary = $"Net storage change: {(net >= 0 ? "+" : "−")}{Format.Bytes(Math.Abs(net))}{(plan.Items.Any(i => i.NeedsConversion) ? " (estimated)" : "")}. Free afterwards: about {Format.Bytes(plan.ProjectedFree)}.",
            sections,
        };
    }

    private static object Row(SelectionNode n, int index) => new
    {
        index, kind = n.Kind.ToString(), key = n.Key, name = n.Name, detail = n.Detail, depth = n.Depth, expanded = n.IsExpanded, hasChildren = n.HasChildren,
        state = n.State.ToString(), size = n.Size > 0 ? Format.Bytes(n.Size) : "",
    };

    /// <summary>With every rule removed, everything is copied as it is.</summary>
    private static ConversionRule LossyCopyRule()
    {
        var r = new ConversionRule { When = RuleWhen.Any, Action = RuleAction.Copy };
        r.SetFormats(ConversionRule.LossyFormats);
        return r;
    }

    public static void Register(Bridge bridge, SyncService sync, LibraryService library, HostDispatcher ui, AppSettings settings, MacNotices notices)
    {
        var state = new SyncMethodsState();
        var ops = new SyncOperations(sync, settings, notices);
        var dialogs = new Dialogs(bridge, state);

        Preset Find(JsonElement args) => sync.Store.GetPreset(Str(args, "id")) ?? throw new ArgumentException("No such device.");
        SelectionTree TreeOf(Preset p, bool rebuild = false)
        {
            lock (state.Trees)
            {
                if (rebuild || !state.Trees.TryGetValue(p.Id, out var t))
                {
                    var expanded = state.Trees.TryGetValue(p.Id, out var old) ? Walk(old).Where(n => n.IsExpanded).Select(n => n.Kind + "|" + n.Key).ToHashSet() : [];
                    t = SelectionTree.Build(library.AllTracks, sync.Playlists.GetAll(), p.Selection);
                    foreach (var n in Walk(t)) if (expanded.Contains(n.Kind + "|" + n.Key)) n.IsExpanded = true;
                    state.Trees[p.Id] = t;
                }
                return t;
            }
        }
        static IEnumerable<SelectionNode> Walk(SelectionTree t)
        {
            IEnumerable<SelectionNode> W(SelectionNode n) => new[] { n }.Concat(n.Children.SelectMany(W));
            return t.Roots.SelectMany(W);
        }
        object TreeReply(Preset p, SelectionTree t, string filter)
        {
            int songs = t.Artists.Leaves().Count(l => l.State == CheckState.Checked);
            int lists = t.Playlists.Children.Count(x => x.State == CheckState.Checked);
            return new { rows = t.Visible(filter).Select(Row).ToList(), summary = $"{songs:N0} songs" + (lists > 0 ? $" + {lists} playlist{(lists == 1 ? "" : "s")}" : "") };
        }

        library.Changed += (_, _) => { lock (state.Trees) state.Trees.Clear(); bridge.Emit("device.refresh", new { }); };
        sync.Playlists.Changed += (_, _) => { lock (state.Trees) state.Trees.Clear(); bridge.Emit("device.refresh", new { }); };

        bridge.Add("device.get", args =>
        {
            var p = Find(args);
            var root = VolumeInfo.Resolve(p.Destination);
            var connected = sync.IsConnected(p) || root != null;
            var where = root != null ? SyncPlanner.TargetDir(root, p) : p.Destination.IsChosen ? p.Destination.DisplayName : "No destination yet";
            var pr = p.Profile;
            return Task.FromResult<object?>(new
            {
                id = p.Id, name = p.Name, connected, chosen = p.Destination.IsChosen, isVolume = p.Destination.Kind == DestinationKind.Volume,
                destination = p.Destination.IsChosen ? p.Destination.DisplayName : "", where, subfolder = p.TargetSubfolder,
                maxBitDepth = pr.MaxBitDepth, maxSampleRate = pr.MaxSampleRate,
                passThrough = pr.PassThrough.Select(c => c.ToString()).ToList(),
                coverMode = p.CoverMode == CoverMode.Resize ? "resize" : "keep", coverMaxPx = p.CoverMaxPx, pattern = p.NamingPattern,
                exportPlaylists = p.ExportPlaylists, writePlayerFiles = p.WritePlayerFiles, selectionEmpty = p.Selection.IsEmpty,
                syncing = sync.SyncingPresetId == p.Id, busy = sync.SyncingPresetId != null,
                // Why Sync is greyed out: shown only when hovering the button. Empty when it can be used.
                message = SyncSummary.SyncDisabledReason(p, connected, sync.SyncingPresetId != null && sync.SyncingPresetId != p.Id) ?? "",
                allowedBitDepths = ConversionProfile.AllowedBitDepths, allowedSampleRates = ConversionProfile.AllowedSampleRates,
                rules = pr.EffectiveRules().Select(r => { var c = r.Clone(); c.SetFormats(c.FormatList()); return c; }).ToList(), ruleChoices = RuleChoices,
            });
        });

        // Settings of a preset. Only the fields sent change; the selection is edited in the tree.
        bridge.Add("device.update", args =>
        {
            var p = Find(args);
            if (args.TryGetProperty("name", out var n) && n.GetString()?.Trim() is { Length: > 0 } name) p.Name = name;
            if (args.TryGetProperty("folder", out var f) && f.GetString() is { Length: > 0 } folder) p.Destination = VolumeInfo.ForFolder(folder, preferVolume: true);
            if (args.TryGetProperty("subfolder", out var sf)) p.TargetSubfolder = (sf.GetString() ?? "").Trim().Trim('\\', '/');
            if (args.TryGetProperty("maxBitDepth", out var b)) p.Profile.MaxBitDepth = b.GetInt32();
            if (args.TryGetProperty("maxSampleRate", out var r)) p.Profile.MaxSampleRate = r.GetInt32();
            if (args.TryGetProperty("passThrough", out var pt))
            {
                var pass = pt.EnumerateArray().Select(x => Enum.TryParse<AudioCodec>(x.GetString(), out var c) ? c : (AudioCodec?)null).OfType<AudioCodec>().ToList();
                pass.AddRange([AudioCodec.Mp3, AudioCodec.Aac]);
                p.Profile.PassThrough = pass.Distinct().ToList();
            }
            if (args.TryGetProperty("rules", out var rl) && rl.ValueKind == JsonValueKind.Array)
            {
                // The rules decide from now on. With none left, everything is copied as it is.
                var parsed = JsonSerializer.Deserialize<List<ConversionRule>>(rl.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
                p.Profile.Rules = parsed.Count > 0 ? parsed : [LossyCopyRule()];
            }
            if (args.TryGetProperty("coverMode", out var cm)) p.CoverMode = cm.GetString() == "resize" ? CoverMode.Resize : CoverMode.KeepAsIs;
            if (args.TryGetProperty("coverMaxPx", out var cp)) p.CoverMaxPx = Math.Clamp(cp.GetInt32(), 100, 3000);
            if (args.TryGetProperty("pattern", out var pa)) p.NamingPattern = string.IsNullOrWhiteSpace(pa.GetString()) ? PathNaming.DefaultPattern : pa.GetString()!.Trim();
            if (args.TryGetProperty("exportPlaylists", out var ep)) p.ExportPlaylists = ep.GetBoolean();
            if (args.TryGetProperty("writePlayerFiles", out var wp)) p.WritePlayerFiles = wp.GetBoolean();
            sync.Save(p);
            lock (state.Snapshots) state.Snapshots.Remove(p.Id);
            return Task.FromResult<object?>(null);
        });

        bridge.Add("device.tree", args =>
        {
            var p = Find(args);
            return Task.FromResult<object?>(TreeReply(p, TreeOf(p, Bool(args, "rebuild")), Str(args, "filter", "")));
        });
        bridge.Add("device.tree.toggle", args =>
        {
            var p = Find(args); var t = TreeOf(p); var filter = Str(args, "filter", "");
            var visible = t.Visible(filter); var i = (int)Int(args, "index", -1);
            if (i < 0 || i >= visible.Count) throw new ArgumentException("No such row.");
            lock (t) { t.Toggle(visible[i]); p.Selection = t.ToSelection(); }
            sync.Save(p);
            return Task.FromResult<object?>(TreeReply(p, t, filter));
        });
        bridge.Add("device.tree.expand", args =>
        {
            var p = Find(args); var t = TreeOf(p); var filter = Str(args, "filter", "");
            var visible = t.Visible(filter); var i = (int)Int(args, "index", -1);
            if (i < 0 || i >= visible.Count) throw new ArgumentException("No such row.");
            visible[i].IsExpanded = !visible[i].IsExpanded;
            return Task.FromResult<object?>(TreeReply(p, t, filter));
        });

        // The plan against the device (reads it only): storage numbers and the contents list.
        bridge.Add("device.contents", async args =>
        {
            var p = Find(args);
            var masters = library.AllTracks.GroupBy(t => PathUtil.Key(t.Path)).ToDictionary(g => g.Key, g => g.First());
            if (VolumeInfo.Resolve(p.Destination) == null)
            {
                // No card: plan against what the last sync left on it, so the next-sync line still works.
                var offline = await sync.PlanOfflineAsync(p);
                var rows0 = offline.Items.Select(i => ContentRow.From(i, masters)).OrderBy(r => r.Item.DestPath, StringComparer.CurrentCultureIgnoreCase).ToList();
                return new { connected = false, summary = SyncSummary.OfflineSongsText(sync.Store.GetManifest(p.Id)), next = SyncSummary.NextLine(offline),
                             nextDetail = SyncSummary.NextDetail(offline, offline: true), storage = (object?)null, rows = rows0.Select(Dto).ToList() };
            }
            DestinationSnapshot? snap;
            lock (state.Snapshots) state.Snapshots.TryGetValue(p.Id, out snap);
            if (snap == null || Bool(args, "fresh")) { snap = await sync.SnapshotAsync(p); lock (state.Snapshots) state.Snapshots[p.Id] = snap; }
            var plan = await sync.PlanAsync(p, snap);
            if (plan == null) return new { connected = false, summary = "", next = "", nextDetail = "", storage = (object?)null, rows = new List<object>() };
            var rows = plan.Items.Select(i => ContentRow.From(i, masters)).OrderBy(r => r.Item.DestPath, StringComparer.CurrentCultureIgnoreCase).ToList();
            return new
            {
                connected = true, summary = "", next = SyncSummary.NextLine(plan), nextDetail = SyncSummary.NextDetail(plan),
                storage = Storage(plan),
                rows = rows.Select(Dto).ToList(),
            };
            // Tag edits happen in place, so they count once, in "kept" (as the Windows storage bar does); free space nets out the same.
            static object Storage(SyncPlan plan)
            {
                var edits = plan.Of(PlanAction.UpdateTags).ToList();
                long newSize = edits.Sum(i => i.EstimatedSize), oldSize = edits.Sum(i => i.ExistingSize);
                return new { total = plan.TotalBytes, free = plan.FreeBytes, other = plan.OtherBytes, kept = plan.KeptBytes + oldSize, toAdd = plan.ToAddBytes - newSize, toRemove = plan.ToRemoveBytes - oldSize,
                             projectedFree = plan.ProjectedFree, fits = plan.Fits, edits = edits.Count, editBytes = oldSize };
            }
            static object Dto(ContentRow r) => new { status = r.Status.ToString(), badge = r.Badge, title = r.Title, subtitle = r.Subtitle, size = r.Size, note = r.Note, trackId = r.Track?.Id };
        });

        // The one-click sync: check, plan, ask (preview), start. Returns when it has started or it is clear it won't.
        bridge.Add("device.sync", async args =>
        {
            var p = Find(args);
            var r = await ui.RunAsync(async () =>
            {
                var res = await ops.StartAsync(dialogs, p);
                if (res.Session != null) StartPolling(bridge, sync, ui, res.Session);
                return res;
            });
            return new { kind = r.Kind.ToString(), message = r.Message };
        });
        bridge.Add("sync.answer", args =>
        {
            var yes = Bool(args, "yes");
            if (yes && Bool(args, "skipAgain")) settings.SyncPreview = false;
            state.Pending?.TrySetResult(yes);
            return Task.FromResult<object?>(null);
        });
        bridge.Add("sync.state", _ => ui.RunAsync(() => Task.FromResult<object?>(Progress(sync.Session))));
        bridge.Add("sync.stop", _ => ui.RunAsync(() => { sync.Session?.Stop(); return Task.FromResult<object?>(null); }));
        bridge.Add("sync.dismiss", _ => ui.RunAsync(() => { if (sync.Session is { } s) sync.Dismiss(s); return Task.FromResult<object?>(null); }));

        bridge.Add("device.logs", args => Task.FromResult<object?>(sync.Store.GetRuns(Str(args, "id"), 20)
            .Select(r => new { path = r.LogPath, at = r.StartedAt.ToString("g"), summary = string.IsNullOrEmpty(r.Summary) ? "interrupted" : r.Summary, errors = r.Errors, cancelled = r.Cancelled }).ToList()));
        bridge.Add("device.log", async args =>
        {
            var path = Str(args, "path");
            // The log of a running sync is still open for writing, so share it.
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return new { text = await reader.ReadToEndAsync() };
        });

        sync.SyncFinished += (_, s) =>
        {
            try { if (sync.Store.GetPreset(s.PresetId) is { } p && VolumeInfo.Resolve(p.Destination) is { } root) RemoveAppleDouble(SyncPlanner.TargetDir(root, p), sync.Store.GetManifest(p.Id).Select(m => m.DestPath)); }
            catch (Exception ex) { ErrorLog.Log(ex); }
        };
        sync.SyncFinished += (_, s) => { lock (state.Snapshots) state.Snapshots.Clear(); bridge.Emit("sync.progress", Progress(s)); bridge.Emit("devices.changed", new { }); };
    }

    /// <summary>
    /// macOS leaves "._name" sidecar files next to files it copies onto FAT/exFAT cards; a player can show them as broken tracks.
    /// Removes only the sidecars of files sync wrote: the preset's manifest entries (<paramref name="owned"/>) and the app's own
    /// .tortunes files, and only while the real file is there. The folder is never searched, so other files are left alone.
    /// </summary>
    public static int RemoveAppleDouble(string target, IEnumerable<string> owned)
    {
        if (!Directory.Exists(target)) return 0;
        var appFiles = new[] { ManifestFile.ManifestName, ManifestFile.JournalName, PlayerFiles.LibraryName, PlayerFiles.FavoritesName }
            .Select(f => ManifestFile.FolderName + "/" + f);
        var n = 0;
        foreach (var rel in owned.Concat(appFiles))
        {
            var file = SyncEngine.SafeFull(target, rel);
            var sidecar = Path.Combine(Path.GetDirectoryName(file)!, "._" + Path.GetFileName(file));
            if (File.Exists(file) && File.Exists(sidecar)) { File.Delete(sidecar); n++; }
        }
        return n;
    }

    private static readonly object PollLock = new();
    private static bool _polling;

    /// <summary>While a sync runs, the app hears its progress about twice a second.</summary>
    private static void StartPolling(Bridge bridge, SyncService sync, HostDispatcher ui, SyncSession session)
    {
        lock (PollLock) { if (_polling) return; _polling = true; }
        var timer = ui.CreateTimer(TimeSpan.FromMilliseconds(400), () => bridge.Emit("sync.progress", Progress(session)));
        timer.Start();
        sync.SyncFinished += Done;
        void Done(object? s, SyncSession finished)
        {
            if (!ReferenceEquals(finished, session)) return;
            timer.Stop(); sync.SyncFinished -= Done;
            lock (PollLock) _polling = false;
        }
    }

    private static object? Progress(SyncSession? s) => s == null ? null : new
    {
        presetId = s.PresetId, title = s.Title, status = s.Status, timeLeft = s.TimeLeft, done = s.Done, total = s.Total, running = s.IsRunning, stopRequested = s.StopRequested,
        logPath = s.LogPath, summary = s.Result?.Summary,
        rows = s.Rows.Take(200).Select(r => new { path = r.Path, activity = r.Activity, state = r.State, error = r.Error }).ToList(),
    };
}
