using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Feeding.Services.Lumen;

// ── Wire DTOs (OpenAI-compatible; LiteLLM speaks this) ──────────────────────

public sealed class LlmChatRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("messages")] public List<LlmMessage> Messages { get; set; } = new();
    [JsonPropertyName("tools")] public List<LlmTool>? Tools { get; set; }
    [JsonPropertyName("temperature")] public double? Temperature { get; set; }
    [JsonPropertyName("max_tokens")] public int? MaxTokens { get; set; }
    [JsonPropertyName("stream")] public bool Stream { get; set; } = true;
    [JsonPropertyName("stream_options")] public StreamOptions? StreamOptions { get; set; }
}

public sealed class StreamOptions
{
    [JsonPropertyName("include_usage")] public bool IncludeUsage { get; set; } = true;
}

public sealed class LlmMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("tool_calls")] public List<LlmToolCall>? ToolCalls { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}

public sealed class LlmTool
{
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public LlmFunctionDef Function { get; set; } = new();
}

public sealed class LlmFunctionDef
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("parameters")] public JsonElement Parameters { get; set; }
}

public sealed class LlmToolCall
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public LlmFunctionCall Function { get; set; } = new();
}

public sealed class LlmFunctionCall
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("arguments")] public string Arguments { get; set; } = string.Empty;
}

public sealed record LlmUsage(int PromptTokens, int CompletionTokens);

/// <summary>
/// One streamed event. Content deltas arrive as they generate; a single terminal
/// event carries the assembled tool calls (if any), finish reason and usage.
/// </summary>
public sealed class LlmStreamEvent
{
    public string? ContentDelta { get; init; }
    public bool IsFinal { get; init; }
    public IReadOnlyList<LlmToolCall>? ToolCalls { get; init; }
    public string? FinishReason { get; init; }
    public LlmUsage? Usage { get; init; }

    /// <summary>
    /// Characters of <c>reasoning_content</c> seen on this turn (terminal event only).
    /// Reasoning models (e.g. <c>deepseek-v4-flash</c>) emit chain-of-thought that is
    /// billed against the request's max_tokens BEFORE any visible content. The TEXT is
    /// deliberately NOT surfaced — only this count — so chain-of-thought never leaves
    /// the server (raw CoT reads as clinical speculation; see ADR-0006). It exists so
    /// callers can distinguish "the model produced nothing" from "the model reasoned
    /// and was cut off before it could answer", which need different recovery.
    /// </summary>
    public int ReasoningChars { get; init; }
}

public interface ILiteLlmClient
{
    /// <summary>Stream a chat completion. Yields content deltas, then one final event.</summary>
    IAsyncEnumerable<LlmStreamEvent> StreamAsync(LlmChatRequest request, CancellationToken ct = default);
}

/// <summary>
/// Typed HttpClient over the LiteLLM gateway (ADR-0001/0007). Consumes the
/// OpenAI-compatible SSE stream, surfacing content deltas and assembling
/// fragmented tool-call deltas by index.
/// </summary>
public sealed class LiteLlmClient : ILiteLlmClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly ILogger<LiteLlmClient> _logger;

    public LiteLlmClient(HttpClient http, IOptions<LiteLlmOptions> options, ILogger<LiteLlmClient> logger)
    {
        _http = http;
        _logger = logger;

        var opts = options.Value;
        if (!string.IsNullOrWhiteSpace(opts.BaseUrl))
        {
            _http.BaseAddress = new Uri(opts.BaseUrl.TrimEnd('/') + "/");
        }
        if (!string.IsNullOrWhiteSpace(opts.ApiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opts.ApiKey);
        }
    }

    public async IAsyncEnumerable<LlmStreamEvent> StreamAsync(
        LlmChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        request.Stream = true;
        request.StreamOptions ??= new StreamOptions();

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(request, SerializerOptions), Encoding.UTF8, "application/json"),
        };

        using var response = await _http.SendAsync(
            httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            // Not what it said: that can repeat the question, and the records sent with it.
            _logger.LogError("LiteLLM returned {Status}", (int)response.StatusCode);
            throw new LiteLlmException((int)response.StatusCode, body);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        // Accumulate fragmented tool-call deltas by their index.
        var toolAcc = new SortedDictionary<int, ToolCallBuilder>();
        string? finishReason = null;
        LlmUsage? usage = null;
        var reasoningChars = 0;   // size of the discarded chain-of-thought (see ReasoningChars)

        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break; // end of stream
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var payload = line["data:".Length..].Trim();
            if (payload == "[DONE]") break;

            JsonDocument doc;
            try { doc = JsonDocument.Parse(payload); }
            catch (JsonException ex) { _logger.LogWarning(ex, "Skipping unparsable SSE chunk"); continue; }

            using (doc)
            {
                var root = doc.RootElement;

                if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
                {
                    usage = ReadUsage(usageEl);
                }

                if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                {
                    continue;
                }

                var choice = choices[0];

                if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                {
                    finishReason = fr.GetString();
                }

                if (!choice.TryGetProperty("delta", out var delta)) continue;

                if (delta.TryGetProperty("content", out var contentEl)
                    && contentEl.ValueKind == JsonValueKind.String)
                {
                    var text = contentEl.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return new LlmStreamEvent { ContentDelta = text };
                    }
                }

                // Chain-of-thought from a reasoning model. Counted, never surfaced.
                if (delta.TryGetProperty("reasoning_content", out var reasoningEl)
                    && reasoningEl.ValueKind == JsonValueKind.String)
                {
                    reasoningChars += reasoningEl.GetString()?.Length ?? 0;
                }

                if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                {
                    AccumulateToolCalls(tcs, toolAcc);
                }
            }
        }

        IReadOnlyList<LlmToolCall>? assembled = toolAcc.Count == 0
            ? null
            : toolAcc.Values.Select(b => b.Build()).ToList();

        yield return new LlmStreamEvent
        {
            IsFinal = true,
            ToolCalls = assembled,
            FinishReason = finishReason,
            Usage = usage,
            ReasoningChars = reasoningChars,
        };
    }

    private static void AccumulateToolCalls(JsonElement toolCalls, SortedDictionary<int, ToolCallBuilder> acc)
    {
        foreach (var tc in toolCalls.EnumerateArray())
        {
            var index = tc.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out var i) ? i : acc.Count;
            if (!acc.TryGetValue(index, out var builder))
            {
                builder = new ToolCallBuilder();
                acc[index] = builder;
            }

            if (tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                var id = idEl.GetString();
                if (!string.IsNullOrEmpty(id)) builder.Id = id;
            }

            if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
            {
                if (fn.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    var name = nameEl.GetString();
                    if (!string.IsNullOrEmpty(name)) builder.Name = name;
                }
                if (fn.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.String)
                {
                    builder.Arguments.Append(argsEl.GetString());
                }
            }
        }
    }

    private static LlmUsage ReadUsage(JsonElement usageEl)
    {
        var prompt = usageEl.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
        var completion = usageEl.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var cv) ? cv : 0;
        return new LlmUsage(prompt, completion);
    }

    private sealed class ToolCallBuilder
    {
        public string Id = string.Empty;
        public string Name = string.Empty;
        public StringBuilder Arguments { get; } = new();

        public LlmToolCall Build() => new()
        {
            Id = Id,
            Function = new LlmFunctionCall { Name = Name, Arguments = Arguments.ToString() },
        };
    }
}

/// <summary>Raised when the gateway returns a non-success status.</summary>
public sealed class LiteLlmException : Exception
{
    public int StatusCode { get; }

    public LiteLlmException(int statusCode, string body)
        // Not what it said: that can repeat the question, and errors are logged.
        : base($"LiteLLM gateway error {statusCode} ({body.Length} characters)")
    {
        StatusCode = statusCode;
    }
}
