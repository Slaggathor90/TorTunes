using Dapper;
using TorTunes.Core.Data;

namespace TorTunes.Core.Home;

/// <summary>A library that is ready to open: its file, its music folder (the file's folder) and this computer's database for it.</summary>
public sealed record LibraryLocation(LibraryInfo Info, string FilePath, string Folder, string DbPath);

public enum StartKind
{
    /// <summary>A library to open.</summary>
    Open,
    /// <summary>Nothing remembered: ask New library or Open library.</summary>
    Choose,
    /// <summary>A remembered library can't be found (disk not connected or moved): ask the person to locate it.</summary>
    NotFound,
}

public sealed record StartResult(StartKind Kind, LibraryLocation? Location = null, KnownLibrary? Missing = null, string Message = "");

public sealed record OpenResult(LibraryLocation? Location, string Error = "");

/// <summary>Decides which library to open and remembers it. Opening switches to that library; it never merges one into another.</summary>
public static class LibraryOpener
{
    /// <summary>Opens an existing library file (picked, double-clicked or remembered).</summary>
    public static OpenResult Open(LibraryRegistry registry, string libraryFile)
    {
        var read = LibraryFile.Read(libraryFile);
        if (read.State == LibraryFileState.Missing) return new(null, "That library file isn't there.");
        if (!read.Ok) return new(null, "That library file can't be read. It may be damaged or made by a newer TorTunes.");
        var folder = LibraryFile.FolderOf(libraryFile);
        var known = registry.Remember(read.Info!, libraryFile);
        return new(new LibraryLocation(read.Info!, Path.GetFullPath(libraryFile), folder, known.DbPath));
    }

    /// <summary>
    /// A new library in the person's music folder. If that folder already has a library file, that one is opened instead
    /// (nothing is replaced).
    /// </summary>
    public static OpenResult CreateIn(LibraryRegistry registry, string musicFolder, string? name = null)
    {
        if (!Directory.Exists(musicFolder)) return new(null, "That folder isn't there.");
        var file = LibraryFile.PathIn(musicFolder);
        if (File.Exists(file)) return Open(registry, file);
        try { LibraryFile.Create(musicFolder, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(null, "Couldn't make the library file there: " + ex.Message); }
        return Open(registry, file);
    }

    /// <summary>
    /// What to do at startup: a library file given on the command line (double-click), else the one open last time,
    /// else the library an older TorTunes used (it gets its library file now), else ask.
    /// </summary>
    public static StartResult Start(LibraryRegistry registry, string? fileFromCommandLine = null)
    {
        if (!string.IsNullOrEmpty(fileFromCommandLine))
        {
            var r = Open(registry, fileFromCommandLine);
            return r.Location != null ? new(StartKind.Open, r.Location) : new(StartKind.Choose, Message: r.Error);
        }

        if (registry.Last() is { } last)
        {
            var r = Open(registry, last.FilePath);
            if (r.Location != null && r.Location.Info.Id == last.Id) return new(StartKind.Open, r.Location);
            return new(StartKind.NotFound, Missing: last, Message: r.Error);
        }

        if (registry.List().Count == 0 && registry.LegacyDbPath is { } legacy && File.Exists(legacy))
            return MigrateLegacy(registry, legacy);
        return new(StartKind.Choose);
    }

    /// <summary>
    /// The library from before library files: its music folder gets a library file and this computer's existing database is kept
    /// as it is. A copy of the database is saved first. Nothing else moves or changes.
    /// </summary>
    public static StartResult MigrateLegacy(LibraryRegistry registry, string dbPath)
    {
        var db = new LibraryDb(dbPath);
        var roots = new RootRepository(db);
        roots.Relocate(); // a folder whose drive letter changed is found first
        var all = roots.GetAll();
        if (HomeKeys.HomeOf(all) is not { } home) return new(StartKind.Choose); // an empty library: start fresh
        if (!Directory.Exists(home.Path))
            return new(StartKind.Choose, Message: $"Your library folder \"{home.Path}\" isn't connected. Connect it and start TorTunes again, or open a library file.");

        var backup = dbPath + ".before-library-file.bak";
        if (!File.Exists(backup))
        {
            using var c = db.Open();
            SqlMapper.Execute(c, "VACUUM INTO @path", new { path = backup });
        }
        var info = LibraryFile.ReadOrCreate(home.Path);
        if (info == null) return new(StartKind.Choose, Message: "The library file in your music folder can't be read.");
        var file = LibraryFile.PathIn(home.Path);
        registry.Remember(info, file, dbPath);
        return new(StartKind.Open, new LibraryLocation(info, file, home.Path, dbPath));
    }
}
