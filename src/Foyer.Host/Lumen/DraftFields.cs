using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Assistants;
using ModelContextProtocol.Protocol;

namespace Foyer.Host.Lumen;

/// <summary>What somebody may put right in a draft: its words, times and choices. Never whose it is or what it's about, which Lumen looked up and they'd have no way to check.</summary>
internal static class DraftFields
{
    public const int Longest = 2_000;
    private static readonly string[] Whose = ["child", "id"];

    public static IReadOnlyList<LumenDraftField> Of(Tool tool, ToolFacts facts, JsonObject arguments)
    {
        if (!tool.InputSchema.TryGetProperty("properties", out var takes)) return [];
        var fields = new List<LumenDraftField>();
        foreach (var each in takes.EnumerateObject())
        {
            var value = arguments[each.Name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : arguments[each.Name] is null ? "" : null;
            if (value is null || each.Name == ToolFacts.OnceId || facts.Ids.ContainsKey(each.Name) || Whose.Contains(each.Name) || each.Name.EndsWith("Id", StringComparison.Ordinal) || Guid.TryParse(value, out _) || !IsText(each.Value)) continue;
            fields.Add(new() { Id = each.Name, Label = Said(each.Name), Value = value, Choices = { Choices(each.Value) } });
        }

        return fields;
    }

    private static bool IsText(JsonElement shape) => shape.ValueKind == JsonValueKind.Object && (shape.TryGetProperty("type", out var type)
        ? type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => t.GetString() == "string") : type.GetString() == "string"
        : Choices(shape).Any());

    private static IEnumerable<string> Choices(JsonElement shape) => shape.TryGetProperty("enum", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!) : [];

    /// <summary>"serveTime" as "Serve time".</summary>
    private static string Said(string name)
    {
        var words = string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));
        return char.ToUpperInvariant(words[0]) + words[1..];
    }
}
