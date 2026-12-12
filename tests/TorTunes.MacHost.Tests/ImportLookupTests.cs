using System.Text.Json;
using TorTunes.Core.Library;
using TorTunes.Core.Models;
using TorTunes.Core.Tags;
using TorTunes.Shared;

namespace TorTunes.MacHost.Tests;

public class ImportLookupTests
{
    [Fact]
    public void Found_tags_name_the_import_copies_and_typed_album_fields_win()
    {
        var dir = Directory.CreateTempSubdirectory("tt-il").FullName;
        var previous = Environment.GetEnvironmentVariable("TORTUNES_DB");
        Environment.SetEnvironmentVariable("TORTUNES_DB", Path.Combine(dir, "db", "library.db"));
        try
        {
            using var library = new LibraryService(new HostDispatcher());
            var bridge = new Bridge(new StringReader(""), new StringWriter());
            var session = new ImportSession(bridge, library, null!);
            var src = Path.Combine(dir, "in", "01.flac");
            Directory.CreateDirectory(Path.GetDirectoryName(src)!);
            File.WriteAllBytes(src, [1, 2, 3]);
            var track = new Track { Id = 0, Path = src, Title = "old", Artist = "A", Album = "Old album" };
            typeof(ImportSession).GetField("_sources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(session, new List<Track> { track });
            lock (LookupMethods.Collected)
                LookupMethods.Collected["t"] = ([(track, new TagChanges { Title = "Found title", TrackNo = 5, Album = "Found album", Genre = "Found genre" })], false);

            var reply = JsonSerializer.Serialize(session.UseLookup("t"));
            Assert.Contains("Found title", reply);
            Assert.Contains("Found album", reply);

            var typed = new ImportSession.Options("copy", "original", dir, false, false, [], [],
                [new ImportSession.AlbumEdit(Grouping.AlbumKey(track), null, null, null, "Typed genre")]);
            var plan = JsonSerializer.Serialize(session.Plan(typed));
            Assert.Contains("05 Found title", plan); // the copy is named from the found tags
            Assert.Contains("Found album", plan); // the found album name, not the typed genre, names the folder
            Assert.Throws<ArgumentException>(() => session.UseLookup("t")); // a token works once
        }
        finally { Environment.SetEnvironmentVariable("TORTUNES_DB", previous); try { Directory.Delete(dir, true); } catch { } }
    }
}
