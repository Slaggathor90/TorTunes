using System.Text.Json;
using System.Text.Json.Nodes;

namespace TorTunes.Core.Home;

/// <summary>One thing kept on the library disk (a playlist, a favorite, a song's id…). Deletions stay as tombstones so they travel too.</summary>
public sealed record HomeItem(string Key, long ChangedTicks, bool Deleted, string ValueJson);

public enum HomeReadState
{
    /// <summary>No file there yet.</summary>
    Missing,
    /// <summary>Read fine.</summary>
    Ok,
    /// <summary>Damaged, or written by a newer TorTunes. Never overwritten.</summary>
    Unreadable,
}

public sealed record HomeReadResult(HomeReadState State, IReadOnlyList<HomeItem> Items, string Writer = "")
{
    public static HomeReadResult Of(HomeReadState s) => new(s, []);
}

/// <summary>
/// The files TorTunes keeps on the library disk (in a ".tortunes" folder inside a library folder), so playlists,
/// favorites and song ids follow the disk between computers. Format: docs/LIBRARY-DISK-FORMAT.md.
/// Writes are atomic (temp file, then rename); the previous version is kept as ".bak".
/// </summary>
public static class HomeFile
{
    public const int Format = 1;
    public const string FolderName = ".tortunes";

    public static string FolderOf(string libraryRoot) => Path.Combine(libraryRoot, FolderName);

    public static HomeReadResult Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return HomeReadResult.Of(HomeReadState.Missing);
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node?["format"] is not JsonValue f || f.GetValue<int>() > Format || node["items"] is not JsonArray arr)
                return HomeReadResult.Of(HomeReadState.Unreadable);
            var items = new List<HomeItem>();
            foreach (var n in arr)
            {
                var o = n as JsonObject ?? throw new JsonException("item");
                items.Add(new HomeItem(o["key"]!.GetValue<string>(), o["changed"]!.GetValue<long>(),
                    o["deleted"]?.GetValue<bool>() ?? false, (o["value"] ?? new JsonObject()).ToJsonString()));
            }
            return new HomeReadResult(HomeReadState.Ok, items, node["writer"]?.GetValue<string>() ?? "");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException or UnauthorizedAccessException or NullReferenceException)
        {
            return HomeReadResult.Of(HomeReadState.Unreadable);
        }
    }

    public static void Write(string path, string writer, IEnumerable<HomeItem> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var arr = new JsonArray();
        foreach (var i in items.OrderBy(i => i.Key, StringComparer.Ordinal))
            arr.Add(new JsonObject
            {
                ["key"] = i.Key, ["changed"] = i.ChangedTicks, ["deleted"] = i.Deleted,
                ["value"] = JsonNode.Parse(i.ValueJson),
            });
        var doc = new JsonObject { ["format"] = Format, ["writer"] = writer, ["saved"] = DateTime.UtcNow.ToString("o"), ["items"] = arr };
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllText(tmp, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
