using System.Text.Json;
using System.Text.Json.Nodes;

namespace TorTunes.Core.Home;

/// <summary>A library file this computer has opened before, and where this computer keeps its database for it.</summary>
public sealed record KnownLibrary(string Id, string Name, string FilePath, string DbPath, string LastOpened);

/// <summary>
/// The libraries this computer remembers (local only, never on a library disk): the library files that were opened here,
/// and which one was open last. TorTunes looks only at these files; any other disk is never read.
/// </summary>
public sealed class LibraryRegistry(string dataFolder, string? legacyDbPath = null)
{
    public const string FileName = "libraries.json";
    private readonly Lock _lock = new();

    public string DataFolder { get; } = dataFolder;
    private string FilePath => Path.Combine(DataFolder, FileName);

    /// <summary>The data folder this computer uses: next to the database (TORTUNES_DB moves it, for tests).</summary>
    public static string DefaultFolder => Path.GetDirectoryName(Path.GetFullPath(Data.LibraryDb.DefaultPath))!;

    /// <summary>The database an older TorTunes used for the one library there was (null: none to look for; tests pass none, so they never reach a real library).</summary>
    public string? LegacyDbPath { get; } = legacyDbPath;

    /// <summary>The registry the app uses: this computer's data folder, and the old single database next to it.</summary>
    public static LibraryRegistry ForThisComputer() => new(DefaultFolder, Data.LibraryDb.DefaultPath);

    /// <summary>Where this computer keeps the database of the library with this id.</summary>
    public string DbPathFor(string libraryId) => Path.Combine(DataFolder, "libraries", libraryId, "library.db");

    public IReadOnlyList<KnownLibrary> List() { lock (_lock) return Load().Libraries; }

    public KnownLibrary? Find(string id) => List().FirstOrDefault(l => l.Id == id);

    public KnownLibrary? FindByFile(string filePath) =>
        List().FirstOrDefault(l => string.Equals(Path.GetFullPath(l.FilePath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));

    /// <summary>The library that was open last, if this computer still remembers it.</summary>
    public KnownLibrary? Last()
    {
        lock (_lock)
        {
            var s = Load();
            return s.Libraries.FirstOrDefault(l => l.Id == s.LastId);
        }
    }

    /// <summary>Remembers this library file (new, or at a new place) and makes it the one to open next time.</summary>
    public KnownLibrary Remember(LibraryInfo info, string filePath, string? dbPath = null)
    {
        lock (_lock)
        {
            var s = Load();
            var old = s.Libraries.FirstOrDefault(l => l.Id == info.Id);
            var entry = new KnownLibrary(info.Id, info.Name, Path.GetFullPath(filePath), dbPath ?? old?.DbPath ?? DbPathFor(info.Id), DateTime.UtcNow.ToString("o"));
            s.Libraries.RemoveAll(l => l.Id == info.Id);
            s.Libraries.Add(entry);
            s.LastId = info.Id;
            Save(s);
            return entry;
        }
    }

    /// <summary>Stops remembering a library. Its database and its files are not touched.</summary>
    public void Forget(string id)
    {
        lock (_lock)
        {
            var s = Load();
            s.Libraries.RemoveAll(l => l.Id == id);
            if (s.LastId == id) s.LastId = "";
            Save(s);
        }
    }

    private sealed class State
    {
        public string LastId = "";
        public List<KnownLibrary> Libraries = [];
    }

    private State Load()
    {
        var s = new State();
        try
        {
            if (!File.Exists(FilePath)) return s;
            var node = JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject;
            s.LastId = node?["last"]?.GetValue<string>() ?? "";
            foreach (var n in node?["libraries"] as JsonArray ?? [])
                if (n is JsonObject o && o["id"]?.GetValue<string>() is { Length: > 0 } id && o["file"]?.GetValue<string>() is { Length: > 0 } file)
                    s.Libraries.Add(new KnownLibrary(id, o["name"]?.GetValue<string>() ?? "", file,
                        o["db"]?.GetValue<string>() is { Length: > 0 } db ? db : DbPathFor(id), o["opened"]?.GetValue<string>() ?? ""));
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            // Damaged list: start again from what we can read. The libraries themselves are on their disks.
            try { File.Copy(FilePath, FilePath + ".damaged", overwrite: true); } catch (IOException) { }
        }
        return s;
    }

    private void Save(State s)
    {
        Directory.CreateDirectory(DataFolder);
        var arr = new JsonArray();
        foreach (var l in s.Libraries)
            arr.Add(new JsonObject { ["id"] = l.Id, ["name"] = l.Name, ["file"] = l.FilePath, ["db"] = l.DbPath, ["opened"] = l.LastOpened });
        var doc = new JsonObject { ["format"] = 1, ["last"] = s.LastId, ["libraries"] = arr };
        var tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllText(tmp, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", overwrite: true);
            File.Move(tmp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
