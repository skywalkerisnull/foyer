using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Foyer.Tests;

/// <summary>What the model does with one request: says something, asks for tools, or fails in one of the ways gateways do.</summary>
/// <param name="Ends">"stop", "length", "error" for one said in the stream, "cut" for hanging up part way, "hang" for never saying more.</param>
/// <param name="Until">It says nothing after its first words until this is done.</param>
public sealed record Turn(string Says = "", (string Tool, object With)[]? Asks = null, string Ends = "stop", HttpStatusCode Status = HttpStatusCode.OK, Task? Until = null, bool Down = false);

/// <summary>Stands in for LiteLLM, and so for every model: never a real one. It answers as the chat completions API streams, in small pieces.</summary>
public sealed class MockGateway : HttpMessageHandler
{
    public const string Key = "sk-the-gateways-own-key";

    /// <summary>Everything that would have left the house.</summary>
    public ConcurrentQueue<JsonObject> Asked { get; } = new();
    public ConcurrentQueue<string?> Keys { get; } = new();

    /// <summary>The models it has. Null for a gateway that doesn't say.</summary>
    public string[]? Aliases { get; set; } = ["mock"];

    /// <summary>Which of its models it says can look at pictures, and can't. Null for a gateway that doesn't say.</summary>
    public Dictionary<string, bool>? Looks { get; set; }

    /// <summary>What happens before it says which models it has.</summary>
    public Func<CancellationToken, Task>? Listing { get; set; }

    /// <summary>What it does with a request, given how many tools' answers it holds since the last question.</summary>
    public Func<JsonObject, int, Turn> Does { get; set; } = (_, _) => new("Hello.");

    public string AllAsked => string.Join('\n', Asked.Select(a => a.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));

    /// <summary>The tools offered in a request.</summary>
    public static string[] Offered(JsonObject request) => [.. request["tools"]!.AsArray().Select(t => t!["function"]!["name"]!.GetValue<string>())];

    /// <summary>The last tool's answer in it.</summary>
    public static string LastFound(JsonObject request) => request["messages"]!.AsArray().Last(m => m!["role"]!.GetValue<string>() == "tool")!["content"]!.GetValue<string>();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsoluteUri == "http://gateway.example:4000/v1/models")
        {
            if (Listing is { } listing) await listing(ct);
            return Aliases is null ? new(HttpStatusCode.BadGateway) : new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = Aliases.Select(a => new { id = a }) })) };
        }

        if (request.RequestUri!.AbsoluteUri == "http://gateway.example:4000/v1/model/info")
            return Looks is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = Looks.Select(l => new { model_name = l.Key, model_info = new { supports_vision = l.Value } }) })) };

        if (request.RequestUri!.AbsoluteUri != "http://gateway.example:4000/v1/chat/completions") throw new InvalidOperationException("Not the gateway: " + request.RequestUri);
        var asked = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
        Asked.Enqueue(asked);
        Keys.Enqueue(request.Headers.Authorization?.Parameter);
        var found = asked["messages"]!.AsArray().Reverse().TakeWhile(m => m!["role"]!.GetValue<string>() != "user").Count(m => m!["role"]!.GetValue<string>() == "tool");
        var turn = Does(asked, found);
        if (turn.Down) throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");
        // A real one's refusal says the question back.
        if (turn.Status != HttpStatusCode.OK) return new(turn.Status) { Content = new StringContent(asked.ToJsonString()) };
        var pipe = new Pipe();
        _ = Task.Run(() => WriteAsync(pipe.Writer, turn), CancellationToken.None);
        return new(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) { Headers = { ContentType = new("text/event-stream") } } };
    }

    private static async Task WriteAsync(PipeWriter to, Turn turn)
    {
        async Task SayAsync(object data) => await to.WriteAsync(Encoding.UTF8.GetBytes($"data: {(data as string) ?? JsonSerializer.Serialize(data)}\n\n"));
        static object Delta(object delta, string? finish = null) => new { choices = new[] { new { index = 0, delta, finish_reason = finish } } };
        await SayAsync(Delta(new { role = "assistant", reasoning_content = "Thinking to itself." }));
        foreach (var (piece, i) in turn.Says.Chunk(7).Select((c, i) => (new string(c), i)))
        {
            if (i == 1 && turn.Until is { } until) await until;
            await SayAsync(Delta(new { content = piece }));
        }

        if (turn.Ends == "hang") return;
        foreach (var ((tool, with), i) in (turn.Asks ?? []).Select((a, i) => (a, i)))
        {
            await SayAsync(Delta(new { tool_calls = new[] { new { index = i, id = $"call_{Guid.NewGuid():N}", type = "function", function = new { name = tool, arguments = "" } } } }));
            foreach (var piece in (with as string ?? JsonSerializer.Serialize(with)).Chunk(9)) await SayAsync(Delta(new { tool_calls = new[] { new { index = i, function = new { arguments = new string(piece) } } } }));
        }

        if (turn.Ends == "error") await SayAsync(new { error = new { message = "upstream failed: " + turn.Says } });
        else if (turn.Ends != "cut")
        {
            await SayAsync(Delta(new { }, turn.Asks is null ? turn.Ends : "tool_calls"));
            await SayAsync(new { choices = Array.Empty<object>(), usage = new { prompt_tokens = 100, completion_tokens = 20, total_tokens = 120 } });
            await SayAsync("[DONE]");
        }

        await to.CompleteAsync();
    }
}
