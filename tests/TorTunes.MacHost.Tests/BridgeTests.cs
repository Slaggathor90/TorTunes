using System.Text.Json;
using TorTunes.MacHost;

namespace TorTunes.MacHost.Tests;

/// <summary>The line protocol, with a pretend app on the other end (BRIDGE.md).</summary>
public class BridgeTests
{
    private static async Task<List<JsonElement>> Talk(Action<Bridge> setup, params string[] lines)
    {
        var output = new StringWriter();
        var bridge = new Bridge(new StringReader(string.Join('\n', lines)), output);
        setup(bridge);
        await bridge.RunAsync();
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
    }

    [Fact]
    public async Task A_request_gets_a_reply_with_the_same_id()
    {
        var replies = await Talk(b => b.Add("add", a => Task.FromResult<object?>(a.GetProperty("x").GetInt32() + 1)),
            """{"id":7,"method":"add","params":{"x":41}}""");
        Assert.Equal(7, replies.Single().GetProperty("id").GetInt64());
        Assert.Equal(42, replies.Single().GetProperty("result").GetInt32());
    }

    [Fact]
    public async Task Unknown_methods_and_failing_methods_answer_with_an_error_and_the_helper_keeps_going()
    {
        var replies = await Talk(b =>
            {
                b.Add("boom", _ => throw new InvalidOperationException("It broke."));
                b.Add("ping", _ => Task.FromResult<object?>("pong"));
            },
            """{"id":1,"method":"nope"}""",
            """{"id":2,"method":"boom"}""",
            """{"id":3,"method":"ping"}""");
        var byId = replies.ToDictionary(r => r.GetProperty("id").GetInt64());
        Assert.Contains("nope", byId[1].GetProperty("error").GetString());
        Assert.Equal("It broke.", byId[2].GetProperty("error").GetString());
        Assert.Equal("pong", byId[3].GetProperty("result").GetString());
    }

    [Fact]
    public async Task A_line_that_is_not_json_is_answered_not_fatal()
    {
        var replies = await Talk(b => b.Add("ping", _ => Task.FromResult<object?>("pong")), "garbage", """{"id":2,"method":"ping"}""");
        Assert.Equal(2, replies.Count);
        Assert.Contains(replies, r => r.TryGetProperty("error", out _));
        Assert.Contains(replies, r => r.TryGetProperty("result", out var v) && v.GetString() == "pong");
    }

    [Fact]
    public async Task Events_have_no_id()
    {
        var replies = await Talk(b => b.Add("go", _ => { b.Emit("library.changed", new { songs = 3 }); return Task.FromResult<object?>(null); }),
            """{"id":1,"method":"go"}""");
        var e = replies.Single(r => r.TryGetProperty("event", out _));
        Assert.Equal("library.changed", e.GetProperty("event").GetString());
        Assert.Equal(3, e.GetProperty("data").GetProperty("songs").GetInt32());
        Assert.False(e.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Many_requests_at_once_never_mix_up_their_lines()
    {
        var requests = Enumerable.Range(1, 200).Select(i => $$"""{"id":{{i}},"method":"slow"}""").ToArray();
        var replies = await Talk(b => b.Add("slow", async _ => { await Task.Delay(1); return new string('x', 5000); }), requests);
        Assert.Equal(200, replies.Count); // every line parsed as JSON on its own, or Talk would have thrown
        Assert.Equal(200, replies.Select(r => r.GetProperty("id").GetInt64()).Distinct().Count());
    }
}
