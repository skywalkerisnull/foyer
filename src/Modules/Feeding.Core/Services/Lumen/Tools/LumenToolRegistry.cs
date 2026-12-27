using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Scoped registry over the read-only <see cref="ILumenTool"/>s (resolved from DI).
/// Surfaces OpenAI-style tool definitions and dispatches calls; tool failures are
/// returned to the model as a JSON error rather than thrown.
/// </summary>
public sealed class LumenToolRegistry : ILumenToolRegistry
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly Dictionary<string, ILumenTool> _tools;
    private readonly ILogger<LumenToolRegistry> _logger;

    public LumenToolRegistry(IEnumerable<ILumenTool> tools, ILogger<LumenToolRegistry> logger)
    {
        _tools = tools.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        _logger = logger;
    }

    public IReadOnlyList<LlmTool> GetToolDefinitions()
    {
        var list = new List<LlmTool>(_tools.Count);
        foreach (var t in _tools.Values)
        {
            using var doc = JsonDocument.Parse(t.ParametersSchemaJson);
            list.Add(new LlmTool
            {
                Function = new LlmFunctionDef
                {
                    Name = t.Name,
                    Description = t.Description,
                    Parameters = doc.RootElement.Clone(),
                },
            });
        }
        return list;
    }

    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct)
    {
        if (!_tools.TryGetValue(name, out var tool))
        {
            return JsonSerializer.Serialize(new { error = $"unknown tool '{name}'" }, Json);
        }

        JsonElement args = default;
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try { using var doc = JsonDocument.Parse(argumentsJson); args = doc.RootElement.Clone(); }
            catch (JsonException) { /* tolerate malformed args → tool uses defaults */ }
        }

        try
        {
            return await tool.ExecuteAsync(args, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lumen tool {Tool} failed", name);
            return JsonSerializer.Serialize(new { error = "tool execution failed" }, Json);
        }
    }
}
