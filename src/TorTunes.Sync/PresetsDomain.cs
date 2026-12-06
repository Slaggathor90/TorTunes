using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;
using TorTunes.Core.Home;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

/// <summary>
/// presets.json on the library disk: what each sync preset includes and how it converts, in a form that means the same
/// on every computer (songs and playlists by id instead of by path or local number). Where a preset syncs to
/// (<see cref="Preset.Destination"/>, a drive on this computer) never travels: each computer picks its own, and a preset that
/// arrives without one waits for it. Songs or playlists not in this library yet are kept aside and put in once they appear.
/// </summary>
public sealed class PresetsDomain(SyncStore store) : IHomeDomain
{
    public string FileName => "presets.json";

    private static readonly string[] BoundFields = ["Tracks", "ExcludedTracks", "Playlists"];

    /// <summary>A preset's JSON without this computer's destination: what decides whether it changed in a way that travels.</summary>
    public static string Portable(string presetJson)
    {
        var o = JsonNode.Parse(presetJson)!.AsObject();
        o.Remove("Destination");
        return o.ToJsonString();
    }

    private sealed record Row(string Id, string Json, long ChangedTicks, long Deleted, string? PendingJson);

    public IReadOnlyList<HomeItem> Export()
    {
        using var c = store.Db.Open();
        Reconcile(c);
        var byPath = c.Query<(string Key, string Uid)>("SELECT path_key, uid FROM tracks WHERE uid <> ''").ToDictionary(r => r.Key, r => r.Uid);
        var plUid = c.Query<(long Id, string Uid)>("SELECT id, uid FROM playlists WHERE deleted = 0 AND uid <> ''").ToDictionary(r => r.Id, r => r.Uid);
        var items = new List<HomeItem>();
        foreach (var r in c.Query<Row>("SELECT id AS Id, json AS Json, changed_ticks AS ChangedTicks, deleted AS Deleted, pending_json AS PendingJson FROM sync_presets"))
        {
            if (r.Deleted != 0) { items.Add(new HomeItem("preset|" + r.Id, r.ChangedTicks, true, "{}")); continue; }
            var o = JsonNode.Parse(r.Json)!.AsObject();
            o.Remove("Destination");
            var sel = o["Selection"]!.AsObject();
            if (r.PendingJson != null)
            {
                foreach (var (name, node) in JsonNode.Parse(r.PendingJson)!.AsObject().ToList()) { sel.Remove(name); sel[name] = node!.DeepClone(); }
            }
            else
            {
                Replace(sel, "Tracks", n => byPath.GetValueOrDefault(n.GetValue<string>()));
                Replace(sel, "ExcludedTracks", n => byPath.GetValueOrDefault(n.GetValue<string>()));
                Replace(sel, "Playlists", n => plUid.GetValueOrDefault(n.GetValue<long>()));
            }
            items.Add(new HomeItem("preset|" + r.Id, r.ChangedTicks, false, o.ToJsonString()));
        }
        return items;
    }

    private static void Replace(JsonObject sel, string field, Func<JsonNode, string?> map)
    {
        if (sel[field] is not JsonArray arr) return;
        var mapped = arr.Select(n => map(n!)).Where(s => s != null).Select(s => (JsonNode)s!).ToArray();
        sel[field] = new JsonArray(mapped);
    }

    public void Import(IReadOnlyList<HomeItem> newer)
    {
        using var c = store.Db.Open();
        using var tx = c.BeginTransaction();
        foreach (var i in newer.Where(i => i.Key.StartsWith("preset|")))
        {
            var id = i.Key["preset|".Length..];
            var local = c.QuerySingleOrDefault<string>("SELECT json FROM sync_presets WHERE id = @id", new { id }, tx);
            if (i.Deleted)
            {
                if (local == null) c.Execute("INSERT INTO sync_presets(id, json, changed_ticks, deleted) VALUES (@id, '{}', @t, 1)", new { id, t = i.ChangedTicks }, tx);
                else c.Execute("UPDATE sync_presets SET deleted = 1, pending_json = NULL, changed_ticks = @t WHERE id = @id; DELETE FROM sync_manifest WHERE preset_id = @id;", new { id, t = i.ChangedTicks }, tx);
                continue;
            }
            JsonObject o;
            try { o = JsonNode.Parse(i.ValueJson)!.AsObject(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { continue; }
            // This computer's destination stays; a preset new here starts without one.
            var destination = local != null && local != "{}" ? JsonNode.Parse(local)!["Destination"]?.DeepClone() : null;
            o["Destination"] = destination ?? JsonSerializer.SerializeToNode(new Destination(), SyncStore.Json);
            var pending = Resolve(c, tx, o["Selection"]!.AsObject());
            c.Execute("""
                INSERT INTO sync_presets(id, json, changed_ticks, deleted, pending_json) VALUES (@id, @json, @t, 0, @pending)
                ON CONFLICT(id) DO UPDATE SET json = excluded.json, changed_ticks = excluded.changed_ticks, deleted = 0, pending_json = excluded.pending_json
                """, new { id, json = o.ToJsonString(), t = i.ChangedTicks, pending }, tx);
        }
        tx.Commit();
    }

    /// <summary>Turns ids in a selection into this computer's paths and numbers (in place). Returns the portable lists to keep aside if some couldn't be resolved, else null.</summary>
    private static string? Resolve(SqliteConnection c, SqliteTransaction? tx, JsonObject sel)
    {
        var tracks = c.Query<(string Uid, string Key)>("SELECT uid, path_key FROM tracks WHERE uid <> ''", transaction: tx).ToDictionary(r => r.Uid, r => r.Key);
        var plIds = c.Query<(string Uid, long Id)>("SELECT uid, id FROM playlists WHERE deleted = 0 AND uid <> ''", transaction: tx).ToDictionary(r => r.Uid, r => r.Id);
        var pending = new JsonObject();
        bool missing = false;
        foreach (var field in BoundFields)
        {
            var uids = (sel[field] as JsonArray)?.Select(n => n!.GetValue<string>()).ToList() ?? [];
            pending[field] = new JsonArray(uids.Select(u => (JsonNode)u).ToArray());
            var arr = new JsonArray();
            foreach (var u in uids)
            {
                if (field == "Playlists" ? plIds.TryGetValue(u, out var pid) && Add(arr, pid) : tracks.TryGetValue(u, out var key) && Add(arr, key)) continue;
                missing = true;
            }
            sel[field] = arr;
        }
        return missing ? pending.ToJsonString() : null;

        static bool Add<T>(JsonArray a, T v) { a.Add(JsonValue.Create(v)); return true; }
    }

    /// <summary>Presets waiting for songs or playlists that weren't there yet get them now, if they've appeared.</summary>
    private static void Reconcile(SqliteConnection c)
    {
        var waiting = c.Query<(string Id, string Json, string Pending)>("SELECT id, json, pending_json FROM sync_presets WHERE pending_json IS NOT NULL AND deleted = 0").AsList();
        if (waiting.Count == 0) return;
        using var tx = c.BeginTransaction();
        foreach (var (id, json, pending) in waiting)
        {
            var o = JsonNode.Parse(json)!.AsObject();
            var sel = o["Selection"]!.AsObject();
            foreach (var (name, node) in JsonNode.Parse(pending)!.AsObject().ToList()) sel[name] = node!.DeepClone();
            var stillPending = Resolve(c, tx, sel);
            c.Execute("UPDATE sync_presets SET json = @json, pending_json = @stillPending WHERE id = @id", new { id, json = o.ToJsonString(), stillPending }, tx);
        }
        tx.Commit();
    }
}
