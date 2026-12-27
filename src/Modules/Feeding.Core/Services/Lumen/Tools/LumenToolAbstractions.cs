using System.Text.Json;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// A single read-only tool the model can call (ADR-0002). Typed params only,
/// never raw SQL; results are compact JSON. Tools wrap existing domain services
/// and are scoped to the one baby, metric + local time.
/// </summary>
public interface ILumenTool
{
    string Name { get; }
    string Description { get; }

    /// <summary>JSON Schema (object) for the function's parameters.</summary>
    string ParametersSchemaJson { get; }

    /// <summary>Execute against parsed arguments; return a JSON string fed back to the model.</summary>
    Task<string> ExecuteAsync(JsonElement args, CancellationToken ct);
}

/// <summary>Builds tool definitions for the LLM request and dispatches calls by name.</summary>
public interface ILumenToolRegistry
{
    IReadOnlyList<LlmTool> GetToolDefinitions();
    Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct);
}
