using System.Text.Json;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>Import to Library for the app (BRIDGE.md). The work is in <see cref="ImportSession"/>.</summary>
public static class ImportMethods
{
    public static void Register(Bridge bridge, ImportSession session)
    {
        bridge.Add("import.scan", args =>
        {
            var paths = args.TryGetProperty("paths", out var p) ? p.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            session.Scan(paths);
            return Task.FromResult<object?>(null);
        });
        bridge.Add("import.plan", args => Task.FromResult<object?>(session.Plan(ImportSession.ReadOptions(args))));
        bridge.Add("import.run", async args => { await session.Run(ImportSession.ReadOptions(args)); return null; });
        bridge.Add("import.cancel", _ => { session.Cancel(); return Task.FromResult<object?>(null); });
    }
}
