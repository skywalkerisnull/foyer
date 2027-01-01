using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Home;
using Foyer.Host.Models;

namespace Foyer.Host.Lumen;

/// <summary>A tool the model asks for. <paramref name="Arguments"/> is JSON as it wrote it, which may be wrong.</summary>
internal sealed record ToolAsk(string Id, string Name, string Arguments);

/// <summary>A piece of what the model writes, or, last, all that came with it.</summary>
internal sealed record Piece(string Text = "", Ending? End = null);

/// <param name="Thinking">What a model that thinks first wrote to itself. Some must be given it back with their tools' answers. Never shown or kept.</param>
internal sealed record Ending(IReadOnlyList<ToolAsk> Tools, string Thinking, bool CutShort, long Sent, long Written);

/// <summary>There's no answer to be had. The message is for the person, and nothing else about it is kept: what a gateway says can repeat the question.</summary>
internal sealed class NoAnswerException(string message, NoAnswer why = NoAnswer.NotAnswering) : Exception(message)
{
    /// <summary>The same for a part's code.</summary>
    public NoAnswer Why { get; } = why;
}

/// <summary>A gateway's address and the key for it, read together.</summary>
internal sealed record Way(string BaseUrl, string ApiKey);

/// <summary>
/// The LiteLLM gateway (<see cref="LumenOptions"/>), by the chat completions API it shares with others. The one way anything goes to a model.
/// Nothing said either way is ever logged. Every request goes to the one model chosen for it: LiteLLM is told to try no other.
/// </summary>
internal sealed class Gateway(IHttpClientFactory clients, IConfiguration configuration, ISettings settings, TimeProvider clock)
{
    public const string Client = "lumen-gateway";
    private const int MostBytes = 8_000_000, MostInALine = 1_000_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5), Glance = TimeSpan.FromMilliseconds(700);
    private readonly Lock held = new();
    private (long At, IReadOnlySet<string>? Aliases)? known;
    private IReadOnlySet<string>? last;
    private Task<IReadOnlySet<string>?>? asking;

    /// <summary>The names LiteLLM has models under, as it said within the last minute. Null when it can't be asked, which says nothing about any of them.</summary>
    public Task<IReadOnlySet<string>?> AliasesAsync(CancellationToken ct) => Fresh().WaitAsync(ct);

    /// <summary>For a page, which doesn't wait: what it last said, however long ago, and whether it's answering. Null when it has never said.</summary>
    public async Task<(IReadOnlySet<string>? Aliases, bool Answering)> GlanceAsync()
    {
        var fresh = Fresh();
        await Task.WhenAny(fresh, Task.Delay(Glance));
        return fresh.IsCompletedSuccessfully && await fresh is { } now ? (now, true) : (last, false);
    }

    /// <summary>Whether it said it hasn't this one. Not when it couldn't be asked.</summary>
    public async Task<bool> IsGoneAsync(string alias, CancellationToken ct) => await AliasesAsync(ct) is { } all && !all.Contains(alias);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long At, bool? Reads)> looks = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a model can look at pictures, as LiteLLM has it (<c>model_info.supports_vision</c>). Null when it doesn't say: not every gateway knows, and nor does every key get to ask.
    /// </summary>
    public async Task<bool?> ReadsPicturesAsync(string alias, CancellationToken ct)
    {
        if (looks.TryGetValue(alias, out var k) && clock.GetElapsedTime(k.At) < settings.Get(ServerSettings.ModelsListed)) return k.Reads;
        bool? reads = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            using var request = Request(HttpMethod.Get, "v1/model/info");
            using var response = await clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(MostInALine, limit.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
                // One name can have several behind it, and any of them may be the one that answers.
                var all = json.RootElement.GetProperty("data").EnumerateArray().Where(m => Text(m, "model_name") == alias)
                    .Select(m => m.TryGetProperty("model_info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("supports_vision", out var can) ? can.ValueKind : JsonValueKind.Null).ToList();
                reads = all.Contains(JsonValueKind.False) ? false : all.Count > 0 && all.All(a => a == JsonValueKind.True) ? true : null;
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException))
        {
        }

        looks[alias] = (clock.GetTimestamp(), reads);
        return reads;
    }

    /// <summary>Asks once for everybody who wants to know, and for nobody in particular.</summary>
    private Task<IReadOnlySet<string>?> Fresh()
    {
        lock (held)
        {
            if (known is { } k && clock.GetElapsedTime(k.At) < settings.Get(ServerSettings.ModelsListed)) return Task.FromResult(k.Aliases);
            return asking is { IsCompleted: false } ? asking : asking = Task.Run(ReadAsync);
        }
    }

    private async Task<IReadOnlySet<string>?> ReadAsync()
    {
        IReadOnlySet<string>? aliases = null;
        using var limit = new CancellationTokenSource(Patience);
        try
        {
            using var request = Request(HttpMethod.Get, "v1/models");
            using var response = await clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(MostInALine, limit.Token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
                aliases = json.RootElement.GetProperty("data").EnumerateArray().Select(m => Text(m, "id")).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
        }

        lock (held)
        {
            known = (clock.GetTimestamp(), aliases);
            last = aliases ?? last;
        }

        return aliases;
    }

    /// <summary>
    /// Where the gateway is just now, and the key for it. Anything that sends records reads this <em>before</em> it checks the yes, and sends there: the gateway can change at any moment, and the old yeses are
    /// gone before it does (<see cref="Home.HouseholdSettings"/>), so an address read first is never one the yes wasn't for.
    /// </summary>
    public Way Now()
    {
        var options = LumenOptions.Of(configuration);
        return new(options.BaseUrl, options.ApiKey);
    }

    private HttpRequestMessage Request(HttpMethod method, string path) => Request(Now(), method, path);

    private static HttpRequestMessage Request(Way way, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(way.BaseUrl.TrimEnd('/') + "/"), path));
        if (way.ApiKey.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", way.ApiKey);
        return request;
    }

    /// <summary>The whole of what's put to the model.</summary>
    public static JsonObject BodyOf(Outgoing going, JsonArray tools, bool mayUseTools, int longest, JsonNode? schema)
    {
        var body = new JsonObject
        {
            ["model"] = going.To.Alias, ["disable_fallbacks"] = true, ["messages"] = going.Messages(), ["max_tokens"] = longest, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        if (tools.Count > 0) (body["tools"], body["tool_choice"]) = (tools.DeepClone(), mayUseTools ? "auto" : "none");
        if (schema is not null) body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "answer", ["schema"] = schema.DeepClone() } };
        return body;
    }

    /// <param name="schema">For an answer in JSON. A model that can't be held to one may still give something else.</param>
    /// <summary>Answers as it's written. The last piece has the ending; without one it throws <see cref="NoAnswerException"/>.</summary>
    /// <summary>For a test: runs once a caller has checked the yes, before anything is sent.</summary>
    internal Func<Task>? Checked { get; set; }

    public async IAsyncEnumerable<Piece> AskAsync(Way way, Outgoing going, JsonArray tools, bool mayUseTools, int longest, JsonNode? schema, [EnumeratorCancellation] CancellationToken ct)
    {
        if (Checked is { } hook) await hook();
        var body = BodyOf(going, tools, mayUseTools, longest, schema);
        using var request = Request(way, HttpMethod.Post, "v1/chat/completions");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        var before = going.Went;
        // Not for the whole answer, which may be long: for each silence in it.
        using var quiet = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, quiet.Token);
        var patience = settings.Get(ServerSettings.ModelQuiet);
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
                // Only when there was nobody to take it is it certain that nothing left.
                if (e is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError } && !before) going.Went = false;
                throw new NoAnswerException("The model can't be reached just now.");
            }
            finally
            {
                quiet.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        going.Went = true;
        using var response = await InTimeAsync(c => clients.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, c));
        if (!response.IsSuccessStatusCode)
        {
            throw new NoAnswerException(response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "The model is busy, or its allowance has run out. Try again later.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The model's gateway refused Foyer. Whoever runs Foyer needs to look at its key.",
                HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge => "The model couldn't take the question. A new conversation, or a shorter question, may do.",
                _ => "The model can't be reached just now.",
            }, going.HasPictures && response.StatusCode is (HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType) ? NoAnswer.NoPictures : NoAnswer.NotAnswering);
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
