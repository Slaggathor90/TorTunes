using TorTunes.Core.Data;
using TorTunes.Core.Library;

namespace TorTunes.Cli;

public static class CliApp
{
    private const string Usage = """
        tortunes-sync — TorTunes command line

        Library:
          library add <folder>        Add a library folder
          library scan [--force]      Scan all library folders
          library list                Show folders and track count

        Options:
          --db <file>                 Use this library database (default: %LOCALAPPDATA%\TorTunes\library.db)
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var list = args.ToList();
        var dbPath = TakeOption(list, "--db") ?? LibraryDb.DefaultPath;

        if (list.Count == 0 || list[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }

        try
        {
            var db = new LibraryDb(dbPath);
            return list[0] switch
            {
                "library" => await LibraryCommand(db, list.Skip(1).ToList()),
                _ => Fail($"Unknown command '{list[0]}'.\n\n{Usage}"),
            };
        }
        catch (Exception ex) when (ex is NestedRootException or IOException or UnauthorizedAccessException)
        {
            return Fail(ex.Message);
        }
    }

    private static async Task<int> LibraryCommand(LibraryDb db, List<string> args)
    {
        var roots = new RootRepository(db);
        switch (args.FirstOrDefault())
        {
            case "add" when args.Count >= 2:
                var r = roots.Add(args[1]);
                Console.WriteLine($"Library folder: {r.Path}");
                return 0;
            case "scan":
                var scanner = new LibraryScanner(db);
                var progress = new Progress<ScanProgress>(p => { if (p.Total > 0) Console.Write($"\rScanning {p.Processed}/{p.Total}   "); });
                var res = await scanner.ScanAllAsync(progress, force: args.Contains("--force"));
                Console.WriteLine($"\rAdded {res.Added}, updated {res.Updated}, removed {res.Removed}, unchanged {res.Unchanged}.");
                foreach (var (path, error) in res.Errors) Console.Error.WriteLine($"  ! {path}: {error}");
                return res.Errors.Count == 0 ? 0 : 2;
            case "list":
                foreach (var root in roots.GetAll()) Console.WriteLine(root.Path);
                Console.WriteLine($"{new TrackRepository(db).Count()} tracks");
                return 0;
            default:
                return Fail(Usage);
        }
    }

    internal static string? TakeOption(List<string> args, string name)
    {
        var i = args.IndexOf(name);
        if (i < 0 || i + 1 >= args.Count) return null;
        var v = args[i + 1];
        args.RemoveRange(i, 2);
        return v;
    }

    internal static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
