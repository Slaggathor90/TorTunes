using TorTunes.Core.Home;
using static TorTunes.MacHost.LibraryMethods;

namespace TorTunes.MacHost;

/// <summary>
/// Which library is open: the start screen's questions (New library, Open library, Locate, Try again). Opening a library
/// switches to it: the choice is remembered, then the helper ends itself and the app starts it again, which opens that library.
/// </summary>
public static class LibraryFileMethods
{
    public static object Current(StartResult start) => new
    {
        state = start.Kind switch { StartKind.Open => "open", StartKind.NotFound => "notfound", _ => "choose" },
        name = start.Location?.Info.Name ?? "",
        file = start.Location?.FilePath ?? "",
        message = start.Message,
        missing = start.Missing is { } m ? new { m.Id, m.Name, file = m.FilePath } : null,
    };

    private static object Answer(OpenResult r) => new { ok = r.Location != null, error = r.Error, name = r.Location?.Info.Name ?? "" };

    /// <param name="registry">The libraries this computer remembers.</param>
    /// <param name="start">What start-up decided (open, choose, not found).</param>
    /// <param name="restart">Called after a successful choice, once the reply is on its way (the app starts the helper again).</param>
    public static void Register(Bridge bridge, LibraryRegistry registry, StartResult start, Action restart)
    {
        bridge.Add("library.current", _ => Task.FromResult<object?>(Current(start)));

        // Only the remembered files are looked at (a disk that isn't connected just shows as not present).
        bridge.Add("library.known", _ => Task.FromResult<object?>(registry.List()
            .Select(l => new { l.Id, l.Name, file = l.FilePath, present = File.Exists(l.FilePath), current = l.Id == start.Location?.Info.Id }).ToList()));

        Task<object?> Done(OpenResult r)
        {
            if (r.Location != null) _ = Task.Delay(300).ContinueWith(_ => restart());
            return Task.FromResult<object?>(Answer(r));
        }

        bridge.Add("library.new", args => Done(LibraryOpener.CreateIn(registry, Str(args, "folder", ""))));
        bridge.Add("library.open", args => Done(LibraryOpener.Open(registry, Str(args, "file", ""))));
        // "Try again" on the not-found screen.
        bridge.Add("library.retry", _ =>
        {
            var s = LibraryOpener.Start(registry);
            return s.Kind == StartKind.Open ? Done(new OpenResult(s.Location)) : Task.FromResult<object?>(new { ok = false, error = s.Message, name = "" });
        });
    }
}
