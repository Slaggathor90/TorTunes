using System.Text.Json;
using TorTunes.Core;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.Sync;

/// <summary>
/// The manifest copy on the destination: {target}/.tortunes/manifest.json plus a small append-only journal,
/// so it is updated after every file without rewriting a large JSON file on the card each time.
/// </summary>
public static class ManifestFile
{
    public const string FolderName = ".tortunes";
    private const string ManifestName = "manifest.json";
    private const string JournalName = "journal.jsonl";

    private sealed record JournalLine(string Op, ManifestEntry? Entry, string? DestPath);

    private static readonly JsonSerializerOptions Compact = new(SyncStore.Json) { WriteIndented = false };

    public static string Dir(string target) => Path.Combine(target, FolderName);

    /// <summary>Reads manifest.json and replays the journal. Null if there is no manifest on the destination.</summary>
    public static ManifestDocument? Read(string target)
    {
        var dir = Dir(target);
        var file = Path.Combine(dir, ManifestName);
        var journal = Path.Combine(dir, JournalName);
        if (!File.Exists(file) && !File.Exists(journal)) return null;

        ManifestDocument doc;
        try
        {
            doc = File.Exists(file) ? JsonSerializer.Deserialize<ManifestDocument>(File.ReadAllText(file), SyncStore.Json) ?? new() : new();
        }
        catch (JsonException)
        {
            doc = new ManifestDocument();
        }

        if (File.Exists(journal))
        {
            var byKey = doc.Entries.ToDictionary(e => SyncStore.DestKey(e.DestPath));
            foreach (var line in File.ReadLines(journal))
            {
                JournalLine? j;
                try { j = JsonSerializer.Deserialize<JournalLine>(line, SyncStore.Json); }
                catch (JsonException) { continue; } // a line cut short by a crash
                if (j == null) continue;
                switch (j.Op)
                {
                    case "set" when j.Entry != null:
                        byKey[SyncStore.DestKey(j.Entry.DestPath)] = j.Entry;
                        break;
                    case "begin" when j.Entry != null:
                        // Written just before a rename. If the file made it with the right size, it's ours.
                        var f = Path.Combine(target, j.Entry.DestPath);
                        if (File.Exists(f) && new FileInfo(f).Length == j.Entry.OutSize)
                            byKey[SyncStore.DestKey(j.Entry.DestPath)] = j.Entry;
                        break;
                    case "remove" when j.DestPath != null:
                        byKey.Remove(SyncStore.DestKey(j.DestPath));
                        break;
                }
                doc.UpdatedAt = DateTime.UtcNow;
            }
            doc.Entries = byKey.Values.ToList();
        }
        foreach (var e in doc.Entries) e.FillFirstSynced(); // manifests written before first-synced times existed
        return doc;
    }

    public static void Begin(string target, ManifestEntry e) => Append(target, new JournalLine("begin", e, null));
    public static void Set(string target, ManifestEntry e) => Append(target, new JournalLine("set", e, null));
    public static void Remove(string target, string destPath) => Append(target, new JournalLine("remove", null, destPath));

    private static void Append(string target, JournalLine line)
    {
        var dir = Dir(target);
        Directory.CreateDirectory(dir);
        using var fs = new FileStream(Path.Combine(dir, JournalName), FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        using var w = new StreamWriter(fs);
        w.WriteLine(JsonSerializer.Serialize(line, Compact));
    }

    /// <summary>Writes the full manifest atomically and clears the journal.</summary>
    public static void WriteFull(string target, Preset preset, IEnumerable<ManifestEntry> entries)
    {
        var dir = Dir(target);
        Directory.CreateDirectory(dir);
        var doc = new ManifestDocument
        {
            PresetId = preset.Id, PresetName = preset.Name, UpdatedAt = DateTime.UtcNow,
            Entries = entries.OrderBy(e => e.DestPath, StringComparer.OrdinalIgnoreCase).ToList(),
        };
        var file = Path.Combine(dir, ManifestName);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(doc, SyncStore.Json));
        File.Move(tmp, file, overwrite: true);
        var journal = Path.Combine(dir, JournalName);
        if (File.Exists(journal)) File.Delete(journal);
        try { File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden); } catch { /* cosmetic */ }
    }

    /// <summary>
    /// Picks the manifest to work from: the DB copy, or the destination copy if it is newer (synced from another PC)
    /// or the DB has none (app reinstalled). Destination entries are re-matched to masters by library-relative path.
    /// </summary>
    public static List<ManifestEntry> LoadForSync(SyncStore store, Preset preset, string target, IReadOnlyList<Track> library)
    {
        var db = store.GetManifest(preset.Id);
        var card = Read(target);
        if (card == null || card.Entries.Count == 0) return db;

        var dbNewest = db.Count == 0 ? DateTime.MinValue : db.Max(e => e.SyncedAt.ToUniversalTime());
        bool useCard = db.Count == 0 || card.UpdatedAt.ToUniversalTime() > dbNewest.AddSeconds(1) ||
                       card.Entries.Count != db.Count && card.UpdatedAt.ToUniversalTime() >= dbNewest;
        if (!useCard) return db;

        var byRel = library.GroupBy(t => t.RelPath, PathUtil.RelComparer).ToDictionary(g => g.Key, g => g.First(), PathUtil.RelComparer);
        var entries = card.Entries.Select(e =>
        {
            var c = e.Clone();
            if (c.Kind == EntryKind.Track && byRel.TryGetValue(c.MasterRelPath, out var t)) c.MasterKey = PathUtil.Key(t.Path);
            else if (c.Kind == EntryKind.Track) c.MasterKey = ""; // master not in this library: will be removed if not selected
            return c;
        }).ToList();
        store.ReplaceManifest(preset.Id, entries);
        return entries;
    }
}
