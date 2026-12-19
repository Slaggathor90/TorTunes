using System.Text.Json;
using TorTunes.Core.Home;

namespace TorTunes.MacHost.Tests;

public class LibraryFileMethodsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tt-lib").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private async Task<List<JsonElement>> Talk(LibraryRegistry reg, StartResult start, Action restart, params string[] lines)
    {
        var output = new StringWriter();
        var bridge = new Bridge(new StringReader(string.Join('\n', lines)), output);
        LibraryFileMethods.Register(bridge, reg, start, restart);
        await bridge.RunAsync();
        await Task.Delay(500); // the restart callback runs a moment after the reply
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
    }

    [Fact]
    public async Task New_then_current_then_known_through_the_bridge()
    {
        var reg = new LibraryRegistry(Path.Combine(_dir, "data")); // no older database: nothing real is touched
        var music = Path.Combine(_dir, "Music"); Directory.CreateDirectory(music);
        var restarted = 0;
        var start = LibraryOpener.Start(reg);
        Assert.Equal(StartKind.Choose, start.Kind);

        var replies = await Talk(reg, start, () => restarted++,
            """{"id":1,"method":"library.current"}""",
            JsonSerializer.Serialize(new { id = 2, method = "library.new", @params = new { folder = music } }),
            """{"id":3,"method":"library.known"}""");
        var byId = replies.ToDictionary(r => r.GetProperty("id").GetInt64());

        Assert.Equal("choose", byId[1].GetProperty("result").GetProperty("state").GetString());
        Assert.True(byId[2].GetProperty("result").GetProperty("ok").GetBoolean());
        Assert.Equal(1, restarted);
        Assert.True(File.Exists(LibraryFile.PathIn(music)));
        Assert.Single(byId[3].GetProperty("result").EnumerateArray());
        Assert.True(byId[3].GetProperty("result")[0].GetProperty("present").GetBoolean());
    }

    [Fact]
    public async Task Opening_a_file_that_is_not_there_says_so_and_does_not_restart()
    {
        var reg = new LibraryRegistry(Path.Combine(_dir, "data"));
        var restarted = 0;
        var replies = await Talk(reg, LibraryOpener.Start(reg), () => restarted++,
            JsonSerializer.Serialize(new { id = 1, method = "library.open", @params = new { file = Path.Combine(_dir, "nope.tortuneslibrary") } }));
        var result = replies.Single().GetProperty("result");
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Contains("isn't there", result.GetProperty("error").GetString());
        Assert.Equal(0, restarted);
    }
}
