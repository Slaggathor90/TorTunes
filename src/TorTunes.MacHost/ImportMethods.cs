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
        // Look Up Online inside Import: the found tags (collected, see lookup.apply) join the plan; the reply says what the Tags step should show.
        bridge.Add("import.useLookup", args => Task.FromResult<object?>(session.UseLookup(args.GetProperty("token").GetString() ?? "")));
        bridge.Add("import.cancel", _ => { session.Cancel(); return Task.FromResult<object?>(null); });
    }
}
