using System.Text.Json;
using System.Text.Json.Nodes;

namespace TorTunes.Core.Home;

public enum LibraryFileState
{
    /// <summary>No library file there.</summary>
    Missing,
    Ok,
    /// <summary>Damaged, or written by a newer TorTunes. Never overwritten.</summary>
    Unreadable,
}

/// <summary>The small library file at the top of the music folder: name, unique id, format. The real data stays in ".tortunes".</summary>
public sealed record LibraryInfo(string Name, string Id, string Created);

public sealed record LibraryFileResult(LibraryFileState State, LibraryInfo? Info)
{
    public bool Ok => State == LibraryFileState.Ok;
}

/// <summary>Reads and writes "TorTunes Library.tortuneslibrary". Format: LIBRARY-DISK-FORMAT.md.</summary>
public static class LibraryFile
{
    public const int Format = 1;
    public const string Extension = ".tortuneslibrary";
    public const string DefaultFileName = "TorTunes Library" + Extension;

    public static string PathIn(string musicFolder) => Path.Combine(musicFolder, DefaultFileName);

    /// <summary>The music folder a library file belongs to: the folder it sits in.</summary>
    public static string FolderOf(string libraryFile) => Path.GetDirectoryName(Path.GetFullPath(libraryFile))!;

    public static LibraryFileResult Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return new(LibraryFileState.Missing, null);
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node?["format"] is not JsonValue f || f.GetValue<int>() > Format) return new(LibraryFileState.Unreadable, null);
            var id = node["id"]?.GetValue<string>() ?? "";
            if (!Guid.TryParse(id, out _)) return new(LibraryFileState.Unreadable, null);
            var name = node["name"]?.GetValue<string>() ?? "";
            return new(LibraryFileState.Ok, new LibraryInfo(name, id, node["created"]?.GetValue<string>() ?? ""));
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            return new(LibraryFileState.Unreadable, null);
        }
    }

    /// <summary>Makes a new library file in <paramref name="musicFolder"/>. Never replaces one that is already there.</summary>
    public static LibraryInfo Create(string musicFolder, string? name = null)
    {
        var path = PathIn(musicFolder);
        if (File.Exists(path)) throw new IOException("There is already a library file in this folder.");
        var info = new LibraryInfo(name ?? new DirectoryInfo(musicFolder).Name, Guid.NewGuid().ToString("D"), DateTime.UtcNow.ToString("o"));
        Write(path, info);
        return info;
    }

    /// <summary>
    /// The library file for a folder: the one that is there, or a new one. Returns null (and writes nothing)
    /// if the file there can't be read.
    /// </summary>
    public static LibraryInfo? ReadOrCreate(string musicFolder)
    {
        var path = PathIn(musicFolder);
        var r = Read(path);
        if (r.Ok) return r.Info;
        if (r.State == LibraryFileState.Unreadable) return null;
        return Create(musicFolder);
    }

    public static void Write(string path, LibraryInfo info)
    {
        var doc = new JsonObject { ["format"] = Format, ["name"] = info.Name, ["id"] = info.Id, ["created"] = info.Created };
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
