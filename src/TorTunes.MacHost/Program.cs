using System.Text;
using TorTunes.Core.Library;
using TorTunes.MacHost;
using TorTunes.Shared;

// stdout belongs to the bridge. Anything else that writes to the console (now or in a library) goes to stderr instead.
var bridgeOut = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
Console.SetOut(Console.Error);
ErrorLog.Handler = ex => Console.Error.WriteLine(ex);

// The library cache lives in the Mac's usual place (TORTUNES_DB still overrides it, for tests).
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TORTUNES_DB")))
    Environment.SetEnvironmentVariable("TORTUNES_DB", Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorTunes", "library.db")); // ~/Library/Application Support

Volumes.Locator = new MacVolumeLocator();

var bridge = new Bridge(Console.In, bridgeOut);
using var library = new LibraryService(new HostDispatcher());
LibraryMethods.Register(bridge, library);

_ = library.StartAsync(); // scan in the background; the app hears about it through events
await bridge.RunAsync();  // ends when the app closes our input
