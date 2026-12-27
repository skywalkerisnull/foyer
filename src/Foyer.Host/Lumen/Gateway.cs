using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Foyer.Host.Lumen;

/// <summary>A tool the model asks for. <paramref name="Arguments"/> is JSON as it wrote it, which may be wrong.</summary>
internal sealed record ToolAsk(string Id, string Name, string Arguments);

/// <summary>A piece of what the model writes, or, last, all that came with it.</summary>
internal sealed record Piece(string Text = "", Ending? End = null);

/// <param name="Thinking">What a model that thinks first wrote to itself. Some must be given it back with their tools' answers. Never shown or kept.</param>
internal sealed record Ending(IReadOnlyList<ToolAsk> Tools, string Thinking, bool CutShort, long Sent, long Written);

/// <summary>There's no answer to be had. The message is for the person, and nothing else about it is kept: what a gateway says can repeat the question.</summary>
internal sealed class NoAnswerException(string message) : Exception(message);

/// <summary>
/// The LiteLLM gateway (<see cref="LumenOptions"/>), by the chat completions API it shares with others. The one way anything Lumen reads leaves the house.
/// Nothing said either way is ever logged.
/// </summary>
internal sealed class Gateway(IHttpClientFactory clients, IConfiguration configuration, TimeProvider clock)
{
    public const string Client = "lumen-gateway";
    private const int MostBytes = 8_000_000, MostInALine = 1_000_000;

    /// <summary>Answers as it's written. The last piece has the ending; without one it throws <see cref="NoAnswerException"/>.</summary>
    public async IAsyncEnumerable<Piece> AskAsync(Outgoing going, JsonArray tools, bool mayUseTools, int longest, [EnumeratorCancellation] CancellationToken ct)
    {
        var options = LumenOptions.Of(configuration);
        var body = new JsonObject
        {
            ["model"] = options.DefaultModel, ["messages"] = going.Messages(), ["max_tokens"] = longest, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        if (tools.Count > 0) (body["tools"], body["tool_choice"]) = (tools.DeepClone(), mayUseTools ? "auto" : "none");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.BaseUrl.TrimEnd('/') + "/"), "v1/chat/completions")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (options.ApiKey.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        // Not for the whole answer, which may be long: for each silence in it.
        using var quiet = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, quiet.Token);
        var patience = TimeSpan.FromSeconds(Math.Max(1, options.QuietSeconds));
        async Task<T> InTimeAsync<T>(Func<CancellationToken, Task<T>> wait)
        {
            quiet.CancelAfter(patience);
            try
            {
                return await wait(either.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new NoAnswerException("The model took too long to say anything.");
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                throw new NoAnswerException("The model can't be reached just now.");
            }
            finally
            {
                quiet.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        using var response = await InTimeAsync(c => clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, c));
        if (!response.IsSuccessStatusCode)
        {
            throw new NoAnswerException(response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "The model is busy, or its allowance has run out. Try again later.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The model's gateway refused Foyer. Whoever runs Foyer needs to look at its key.",
                HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge => "The model couldn't take the question. A new conversation, or a shorter question, may do.",
                _ => "The model can't be reached just now.",
            });
        }

        await using var stream = await InTimeAsync(c => response.Content.ReadAsStreamAsync(c));
        var (block, line) = (new byte[8192], new ArrayBufferWriter<byte>());
        var (at, had, all) = (0, 0, 0L);
        // By hand, as a reader would hold a line however long it got. Everything it sends counts, whether or not it's anything.
        async Task<string?> NextLineAsync()
        {
            line.ResetWrittenCount();
            while (true)
            {
                if (at == had)
                {
                    (at, had) = (0, await InTimeAsync(c => stream.ReadAsync(block, c).AsTask()));
                    if (had == 0) return line.WrittenCount == 0 ? null : Encoding.UTF8.GetString(line.WrittenSpan);
                    if ((all += had) > MostBytes) throw new NoAnswerException("The model wouldn't stop.");
                }

                var end = Array.IndexOf(block, (byte)'\n', at, had - at);
                line.Write(block.AsSpan(at, (end < 0 ? had : end) - at));
                at = end < 0 ? had : end + 1;
                if (line.WrittenCount > MostInALine) throw new NoAnswerException("The model wouldn't stop.");
                if (end >= 0) return Encoding.UTF8.GetString(line.WrittenSpan);
            }
        }

        var asks = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
        var thinking = new StringBuilder();
        string? finish = null;
        var (sent, written, begun) = (0L, 0L, false);
        while (await NextLineAsync() is { } said)
        {
            if (!said.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = said[5..].Trim();
            if (data == "[DONE]") break;
            var text = "";
            try
            {
                using var json = JsonDocument.Parse(data);
                var root = json.RootElement;
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) throw new NoAnswerException("The model stopped part way.");
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object) (sent, written) = (Count(usage, "prompt_tokens"), Count(usage, "completion_tokens"));
                if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                {
                    var choice = choices[0];
                    finish = Text(choice, "finish_reason") is { Length: > 0 } why ? why : finish;
                    if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                    {
                        text = Text(delta, "content");
                        thinking.Append(Text(delta, "reasoning_content"));
                        if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array) foreach (var call in calls.EnumerateArray()) Add(asks, call);
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                throw new NoAnswerException("The model stopped part way.");
            }

            // The first of anything says it has begun, even if it's only thinking.
            if (text.Length > 0 || !begun) yield return new(text);
            begun = true;
        }

        // It hung up in the middle: what there is may leave out the part that mattered.
        if (finish is null) throw new NoAnswerException("The model stopped part way.");
        yield return new(End: new([.. asks.Values.Where(a => a.Name.Length > 0).Select((a, i) => new ToolAsk(a.Id.Length > 0 ? a.Id : $"call_{i}", a.Name, a.Arguments.ToString()))], thinking.ToString(), finish == "length", sent, written));
    }

    private static void Add(SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)> asks, JsonElement call)
    {
        var index = call.TryGetProperty("index", out var at) && at.TryGetInt32(out var n) ? n : asks.Count;
        var (id, name, arguments) = asks.TryGetValue(index, out var so) ? so : ("", "", new StringBuilder());
        if (Text(call, "id") is { Length: > 0 } said) id = said;
        if (call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
        {
            if (Text(function, "name") is { Length: > 0 } called) name = called;
            arguments.Append(Text(function, "arguments"));
        }

        asks[index] = (id, name, arguments);
    }

    private static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    private static long Count(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.TryGetInt64(out var n) ? n : 0;
}
