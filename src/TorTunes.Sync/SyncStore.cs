using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using TorTunes.Core;
using TorTunes.Core.Data;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

public sealed record SyncRunInfo(long Id, string PresetId, DateTime StartedAt, DateTime? FinishedAt, string Summary, string LogPath, bool Cancelled, int Errors);

/// <summary>Presets, per-preset manifests and sync run history in the library DB.</summary>
public sealed class SyncStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly LibraryDb _db;

    /// <summary>The library database this store lives in (favorites and waveforms are read from it during sync).</summary>
    public LibraryDb Db => _db;

    public SyncStore(LibraryDb db)
    {
        _db = db;
        using var c = db.Open();
        c.Execute("""
            CREATE TABLE IF NOT EXISTS sync_presets (
                id    TEXT PRIMARY KEY,
                json  TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS sync_manifest (
                preset_id       TEXT NOT NULL,
                dest_key        TEXT NOT NULL,
                kind            INTEGER NOT NULL,
                dest_path       TEXT NOT NULL,
                master_rel_path TEXT NOT NULL,
                master_key      TEXT NOT NULL,
                master_audio_hash TEXT NOT NULL,
                master_tag_hash TEXT NOT NULL,
                profile_hash    TEXT NOT NULL,
                action          TEXT NOT NULL,
                out_codec       TEXT NOT NULL,
                out_bit_depth   INTEGER NOT NULL,
                out_sample_rate INTEGER NOT NULL,
                out_size        INTEGER NOT NULL,
                synced_at       TEXT NOT NULL,
                PRIMARY KEY (preset_id, dest_key)
            );
            CREATE INDEX IF NOT EXISTS ix_sync_manifest_master ON sync_manifest(preset_id, master_key);
            CREATE TABLE IF NOT EXISTS sync_runs (
                id          INTEGER PRIMARY KEY,
                preset_id   TEXT NOT NULL,
                started_at  TEXT NOT NULL,
                finished_at TEXT,
                summary     TEXT NOT NULL DEFAULT '',
                log_path    TEXT NOT NULL DEFAULT '',
                cancelled   INTEGER NOT NULL DEFAULT 0,
                errors      INTEGER NOT NULL DEFAULT 0
            );
            """);
        AddFirstSyncedColumn();
        FoldKeysOnce();
        AddPresetHomeColumns();
    }

    /// <summary>
    /// Presets travel with the library disk (see PresetsDomain): each has a change time, a deleted preset stays as a
    /// marker, and pending_json keeps selections whose songs or playlists weren't in this library yet.
    /// </summary>
    private void AddPresetHomeColumns()
    {
        using var c = _db.Open();
        void Add(string column, string definition)
        {
            if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('sync_presets') WHERE name = @column", new { column }) == 0)
                c.Execute($"ALTER TABLE sync_presets ADD COLUMN {column} {definition};");
        }
        Add("changed_ticks", "INTEGER NOT NULL DEFAULT 0");
        Add("deleted", "INTEGER NOT NULL DEFAULT 0");
        Add("pending_json", "TEXT");
        c.Execute("UPDATE sync_presets SET changed_ticks = @now WHERE changed_ticks = 0", new { now = DateTime.UtcNow.Ticks });
    }

    /// <summary>
    /// When each song was first copied to the destination (JM21 step 3). Rows from before take their synced time.
    /// </summary>
    private void AddFirstSyncedColumn()
    {
        using var c = _db.Open();
        if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('sync_manifest') WHERE name = 'first_synced_at'") == 0)
            c.Execute("ALTER TABLE sync_manifest ADD COLUMN first_synced_at TEXT NOT NULL DEFAULT '';");
        c.Execute("UPDATE sync_manifest SET first_synced_at = synced_at WHERE first_synced_at = '';");
    }

    /// <summary>
    /// Path keys now ignore how accented letters are stored (see PathUtil.Key). Recomputes the saved manifest keys
    /// once, so songs synced before aren't seen as different files.
    /// </summary>
    private void FoldKeysOnce()
    {
        if (_db.GetSetting("sync_keys_folded") == "1") return;
        using (var c = _db.Open())
        using (var tx = c.BeginTransaction())
        {
            var rows = c.Query<(string PresetId, string DestKey, string DestPath, string MasterKey)>(
                "SELECT preset_id, dest_key, dest_path, master_key FROM sync_manifest", transaction: tx).AsList();
            foreach (var (presetId, oldDest, destPath, oldMaster) in rows)
            {
                var destKey = DestKey(destPath);
                var masterKey = PathUtil.Fold(oldMaster);
                if (destKey == oldDest && masterKey == oldMaster) continue;
                c.Execute("""
                    UPDATE OR IGNORE sync_manifest SET dest_key = @destKey, master_key = @masterKey
                    WHERE preset_id = @presetId AND dest_key = @oldDest
                    """, new { destKey, masterKey, presetId, oldDest }, tx);
            }
            tx.Commit();
        }
        _db.SetSetting("sync_keys_folded", "1");
    }

    public event EventHandler? PresetsChanged;

    internal static long Now() => DateTime.UtcNow.Ticks - DateTime.UtcNow.Ticks % TimeSpan.TicksPerMillisecond;

    /// <summary>Raises <see cref="PresetsChanged"/> (presets were changed from the library disk).</summary>
    public void RaisePresetsChanged() => PresetsChanged?.Invoke(this, EventArgs.Empty);

    // ---------- presets ----------

    public IReadOnlyList<Preset> GetPresets()
    {
        using var c = _db.Open();
        return c.Query<string>("SELECT json FROM sync_presets WHERE deleted = 0")
            .Select(j => JsonSerializer.Deserialize<Preset>(j, Json)!)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public Preset? GetPreset(string idOrName) =>
        GetPresets().FirstOrDefault(p => p.Id == idOrName) ??
        GetPresets().FirstOrDefault(p => string.Equals(p.Name, idOrName, StringComparison.CurrentCultureIgnoreCase));

    public void SavePreset(Preset p)
    {
        using var c = _db.Open();
        var json = JsonSerializer.Serialize(p, Json);
        // The change time moves only when what travels changes (not when only this computer's destination does).
        var old = c.QuerySingleOrDefault<string>("SELECT json FROM sync_presets WHERE id = @id AND deleted = 0", new { id = p.Id });
        var changed = old == null || PresetsDomain.Portable(old) != PresetsDomain.Portable(json);
        c.Execute("""
            INSERT INTO sync_presets(id, json, changed_ticks, deleted) VALUES (@id, @json, @now, 0)
            ON CONFLICT(id) DO UPDATE SET json = excluded.json, deleted = 0, pending_json = NULL,
                changed_ticks = CASE WHEN @changed = 1 OR deleted = 1 THEN @now ELSE changed_ticks END
            """, new { id = p.Id, json, now = Now(), changed = changed ? 1 : 0 });
        PresetsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes the preset and its manifest from the DB. Files on the destination are left alone.</summary>
    public void DeletePreset(string id)
    {
        using var c = _db.Open();
        // Kept as a marker so the deletion reaches the library disk and the other computer.
        c.Execute("UPDATE sync_presets SET deleted = 1, pending_json = NULL, changed_ticks = @now WHERE id = @id; DELETE FROM sync_manifest WHERE preset_id = @id;", new { id, now = Now() });
        PresetsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------- manifest ----------

    public List<ManifestEntry> GetManifest(string presetId)
    {
        using var c = _db.Open();
        return c.Query<ManifestRow>("SELECT * FROM sync_manifest WHERE preset_id = @presetId", new { presetId })
            .Select(r => r.ToEntry()).ToList();
    }

    public void Upsert(string presetId, ManifestEntry e)
    {
        using var c = _db.Open();
        UpsertCore(c, null, presetId, e);
    }

    public void ReplaceManifest(string presetId, IEnumerable<ManifestEntry> entries)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("DELETE FROM sync_manifest WHERE preset_id = @presetId", new { presetId }, tx);
        foreach (var e in entries) UpsertCore(c, tx, presetId, e);
        tx.Commit();
    }

    public void Remove(string presetId, string destPath)
    {
        using var c = _db.Open();
        c.Execute("DELETE FROM sync_manifest WHERE preset_id = @presetId AND dest_key = @key", new { presetId, key = DestKey(destPath) });
    }

    public static string DestKey(string destPath) => PathUtil.Fold(destPath.Replace('\\', '/'));

    /// <summary>
    /// A library folder moved (e.g. its drive letter changed): point the synced songs' masters at the new path, so
    /// the next sync sees them as the same songs instead of removing and copying them all again.
    /// </summary>
    public int RemapMasters(string oldRoot, string newRoot)
    {
        var oldKey = PathUtil.FolderPrefix(PathUtil.Key(oldRoot));
        var newKey = PathUtil.FolderPrefix(PathUtil.Key(newRoot));
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var rows = c.Query<(string PresetId, string DestKey, string MasterKey)>(
            "SELECT preset_id, dest_key, master_key FROM sync_manifest WHERE master_key <> ''", transaction: tx).AsList();
        int n = 0;
        foreach (var (presetId, destKey, masterKey) in rows)
        {
            if (!masterKey.StartsWith(oldKey, StringComparison.Ordinal)) continue;
            c.Execute("UPDATE sync_manifest SET master_key = @key WHERE preset_id = @presetId AND dest_key = @destKey",
                new { key = newKey + masterKey[oldKey.Length..], presetId, destKey }, tx);
            n++;
        }
        tx.Commit();
        return n;
    }

    private static void UpsertCore(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction? tx, string presetId, ManifestEntry e)
    {
        c.Execute("""
            INSERT INTO sync_manifest (preset_id, dest_key, kind, dest_path, master_rel_path, master_key, master_audio_hash,
                master_tag_hash, profile_hash, action, out_codec, out_bit_depth, out_sample_rate, out_size, synced_at, first_synced_at)
            VALUES (@presetId, @destKey, @Kind, @DestPath, @MasterRelPath, @MasterKey, @MasterAudioHash, @MasterTagHash,
                @ProfileHash, @Action, @OutCodec, @OutBitDepth, @OutSampleRate, @OutSize, @SyncedAt, @FirstSyncedAt)
            ON CONFLICT(preset_id, dest_key) DO UPDATE SET
                kind = excluded.kind, dest_path = excluded.dest_path, master_rel_path = excluded.master_rel_path,
                master_key = excluded.master_key, master_audio_hash = excluded.master_audio_hash,
                master_tag_hash = excluded.master_tag_hash, profile_hash = excluded.profile_hash, action = excluded.action,
                out_codec = excluded.out_codec, out_bit_depth = excluded.out_bit_depth,
                out_sample_rate = excluded.out_sample_rate, out_size = excluded.out_size, synced_at = excluded.synced_at,
                first_synced_at = excluded.first_synced_at
            """, new
        {
            presetId, destKey = DestKey(e.DestPath), Kind = (int)e.Kind, e.DestPath, e.MasterRelPath, e.MasterKey,
            e.MasterAudioHash, e.MasterTagHash, e.ProfileHash, e.Action, e.OutCodec, e.OutBitDepth, e.OutSampleRate, e.OutSize,
            SyncedAt = e.SyncedAt.ToString("O"),
            FirstSyncedAt = (e.FirstSyncedAt == default ? e.SyncedAt : e.FirstSyncedAt).ToString("O"),
        }, tx);
    }

    private sealed class ManifestRow
    {
        public long Kind { get; set; }
        public string DestPath { get; set; } = "";
        public string MasterRelPath { get; set; } = "";
        public string MasterKey { get; set; } = "";
        public string MasterAudioHash { get; set; } = "";
        public string MasterTagHash { get; set; } = "";
        public string ProfileHash { get; set; } = "";
        public string Action { get; set; } = "";
        public string OutCodec { get; set; } = "";
        public long OutBitDepth { get; set; }
        public long OutSampleRate { get; set; }
        public long OutSize { get; set; }
        public string SyncedAt { get; set; } = "";
        public string FirstSyncedAt { get; set; } = "";

        public ManifestEntry ToEntry() => new()
        {
            Kind = (EntryKind)Kind, DestPath = DestPath, MasterRelPath = MasterRelPath, MasterKey = MasterKey,
            MasterAudioHash = MasterAudioHash, MasterTagHash = MasterTagHash, ProfileHash = ProfileHash, Action = Action,
            OutCodec = OutCodec, OutBitDepth = (int)OutBitDepth, OutSampleRate = (int)OutSampleRate, OutSize = OutSize,
            SyncedAt = Parse(SyncedAt),
            FirstSyncedAt = FirstSyncedAt.Length > 0 ? Parse(FirstSyncedAt) : Parse(SyncedAt),
        };

        private static DateTime Parse(string s) =>
            DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : default;
    }

    // ---------- runs ----------

    public long StartRun(string presetId, string logPath)
    {
        using var c = _db.Open();
        return c.ExecuteScalar<long>("INSERT INTO sync_runs(preset_id, started_at, log_path) VALUES (@presetId, @now, @logPath) RETURNING id",
            new { presetId, now = DateTime.Now.ToString("O"), logPath });
    }

    public void FinishRun(long id, string summary, bool cancelled, int errors)
    {
        using var c = _db.Open();
        c.Execute("UPDATE sync_runs SET finished_at = @now, summary = @summary, cancelled = @cancelled, errors = @errors WHERE id = @id",
            new { id, now = DateTime.Now.ToString("O"), summary, cancelled, errors });
    }

    public IReadOnlyList<SyncRunInfo> GetRuns(string presetId, int limit = 50)
    {
        using var c = _db.Open();
        return c.Query("SELECT * FROM sync_runs WHERE preset_id = @presetId ORDER BY id DESC LIMIT @limit", new { presetId, limit })
            .Select(r => new SyncRunInfo((long)r.id, (string)r.preset_id, DateTime.Parse((string)r.started_at),
                r.finished_at == null ? null : DateTime.Parse((string)r.finished_at), (string)r.summary, (string)r.log_path,
                (long)r.cancelled != 0, (int)(long)r.errors))
            .ToList();
    }
}
