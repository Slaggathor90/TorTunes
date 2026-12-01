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
