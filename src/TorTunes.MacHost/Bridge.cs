using System.Text.Json;

namespace TorTunes.MacHost;

/// <summary>
/// The line protocol between the Swift app and this helper (BRIDGE.md). One JSON object per line.
/// Request  {"id":1,"method":"library.albums","params":{...}}
/// Reply    {"id":1,"result":...}  or  {"id":1,"error":"message"}
/// Event    {"event":"library.changed","data":...}  (no id; the helper tells the app something happened)
/// Only this class writes to the output, under one lock, so replies and events never mix on a line.
/// </summary>
public sealed class Bridge(TextReader input, TextWriter output)
{
    public delegate Task<object?> Method(JsonElement args);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, Method> _methods = [];
    private readonly object _gate = new();

    public void Add(string name, Method method) => _methods[name] = method;

    public void Emit(string name, object? data = null) => Write(new { @event = name, data });

    /// <summary>Handles requests until the input ends (the app quit), then waits for the ones still running.</summary>
    public async Task RunAsync()
    {
        var running = new List<Task>();
        while (await input.ReadLineAsync() is { } line)
        {
            if (line.Length == 0) continue;
            running.Add(HandleAsync(line)); // one slow request (a cover) doesn't hold up the rest
            running.RemoveAll(t => t.IsCompleted);
        }
        await Task.WhenAll(running);
    }

    private async Task HandleAsync(string line)
    {
        long? id = null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var i) && i.TryGetInt64(out var n) ? n : null;
            var name = root.TryGetProperty("method", out var m) ? m.GetString() : null;
            if (name == null || !_methods.TryGetValue(name, out var method))
            {
                Write(new { id, error = $"Unknown method: {name}" });
                return;
            }
            var args = root.TryGetProperty("params", out var p) ? p.Clone() : JsonDocument.Parse("{}").RootElement;
            Write(new { id, result = await method(args) });
        }
        catch (Exception ex) // a bad request or a failing method must never end the helper
        {
            Shared.ErrorLog.Log(ex);
            Write(new { id, error = ex.Message });
        }
    }

    private void Write(object message)
    {
        var text = JsonSerializer.Serialize(message, Json);
        lock (_gate) output.WriteLine(text);
    }
}
