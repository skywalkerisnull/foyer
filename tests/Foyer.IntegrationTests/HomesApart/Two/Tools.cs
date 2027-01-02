using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Every tool that /mcp lists, asked as an assistant's calls come: what each takes is what it says it takes.</summary>
public sealed class Tools
{
    public sealed record Tool(string Name, string Part, bool OnlyLooks, JsonObject Takes, IReadOnlySet<string> Needs);

    private readonly Own own;
    private readonly SortedSet<string> unknown = new(StringComparer.Ordinal);

    public IReadOnlyList<Tool> All { get; }
    public IReadOnlyCollection<string> Unknown => unknown;

    private Tools(Own own, IReadOnlyList<Tool> all) => (this.own, All) = (own, all);

    public static HttpClient Speaks(HttpClient assistant)
    {
        assistant.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        assistant.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return assistant;
    }

    public static async Task<Tools> OfAsync(HttpClient assistant, Own own, CancellationToken ct)
    {
        var parts = MadeUpHome.Real().SelectMany(m => m.Tools.SelectMany(t => t.GetMethods()).Select(t => (t.GetCustomAttribute<McpServerToolAttribute>()?.Name, Part: MadeUpHome.Parts.First(p => m.GetType().Assembly.GetName().Name!.StartsWith(p, StringComparison.OrdinalIgnoreCase)))))
            .Where(t => t.Name is not null).ToDictionary(t => t.Name!, t => t.Part);
        var all = new List<Tool>();
        string? next = null;
        do
        {
            var said = await Answers.AskAsync(assistant, Call("tools/list", next is null ? [] : new() { ["cursor"] = next }).Request(i => i), ct);
            Assert.True(said.IsFine, $"An assistant wasn't told which tools there are: {said}");
            var result = JsonNode.Parse(Regex.Match(said.Text, @"\{.*\}", RegexOptions.Singleline).Value)!["result"]!;
            foreach (var t in result["tools"]!.AsArray())
                all.Add(new((string)t!["name"]!, parts.GetValueOrDefault((string)t["name"]!, "foyer"), (bool?)t["annotations"]?["readOnlyHint"] == true, t["inputSchema"]!["properties"]?.AsObject() ?? [], (t["inputSchema"]!["required"]?.AsArray() ?? []).Select(r => $"{r}").ToHashSet()));
            next = (string?)result["nextCursor"];
        }
        while (next is not null);

        return new(own, all);
    }

    private static Ask Call(string method, JsonObject with, string? name = null) =>
        new("tool " + (name ?? method), "POST", "/mcp", new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = with }.ToJsonString(Plain));

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>With everything it takes, and one that only looks with no more than one id besides what it must have.</summary>
    public IEnumerable<Ask> Of(Tool tool, int nth)
    {
        var ids = tool.Takes.Select(t => (Name: t.Key, Table: TableOf(tool, t.Key, t.Value!))).Where(t => !string.IsNullOrEmpty(t.Table)).Select(t => (t.Name, Table: t.Table!)).ToList();
        var picked = own.Pick(ids, nth);
        if (!tool.OnlyLooks) yield return Made(_ => true);
        yield return Made(tool.Needs.Contains);
        foreach (var one in picked.Keys.Where(k => !tool.Needs.Contains(k))) yield return Made(n => n == one || tool.Needs.Contains(n));

        Ask Made(Func<string, bool> wanted)
        {
            var with = new JsonObject();
            foreach (var (name, takes) in tool.Takes.Where(t => wanted(t.Key)))
                if (Value(tool, name, takes!, picked) is { } value) with[name] = value;
            var ask = Call("tools/call", new() { ["name"] = tool.Name, ["arguments"] = with }, tool.Name);
            // Feeding's ids are numbers, and a tool takes no number in quotes.
            return ask with { Body = ask.Body!.Replace("\"#«", "«", StringComparison.Ordinal).Replace("»#\"", "»", StringComparison.Ordinal) };
        }
    }

    private string? TableOf(Tool tool, string name, JsonNode takes)
    {
        if (!Regex.IsMatch(name, "(^i|I)ds?$|^(child|recipe|bed|plant|thing|account|person|entry|meal)$")) return null;
        var types = TypesOf(takes["type"] is JsonValue v && $"{v}" == "array" ? takes["items"]! : takes);
        if (!types.Any(t => t is "string" or "integer")) return null;
        var table = name is "id" or "ids" ? Regex.Split(tool.Name, "_").Reverse().Select(w => own.TableOf(tool.Part, w)).FirstOrDefault(t => !string.IsNullOrEmpty(t)) : own.TableOf(tool.Part, name);
        if (table is null) unknown.Add($"{tool.Name}: {name}");
        return table;
    }

    private static List<string> TypesOf(JsonNode takes) => takes["type"] is JsonArray many ? [.. many.Select(m => $"{m}")] : [$"{takes["type"]}"];

    private static JsonNode? Value(Tool tool, string name, JsonNode takes, Dictionary<string, string> picked)
    {
        var type = TypesOf(takes).First(t => t != "null");
        if (picked.TryGetValue(name, out var id)) return type == "array" ? new JsonArray(Value(tool, name, takes["items"]!, picked)) : type == "integer" ? $"#{Ask.Marked(id)}#" : Ask.Marked(id);
        if (takes["enum"] is JsonArray { Count: > 0 } words) return words.First(w => w is not null)!.DeepClone();
        return type switch
        {
            "array" => takes["items"] is { } items && Value(tool, name, items, picked) is { } one ? new JsonArray(one) : new JsonArray(),
            "integer" or "number" => 1, "boolean" => true,
            "object" => new JsonObject((takes["properties"]?.AsObject() ?? []).Select(p => KeyValuePair.Create(p.Key, Value(tool, p.Key, p.Value!, picked))).Where(p => p.Value is not null)),
            "string" => Regex.IsMatch(name, "(?i)(date|day|week|from|until|since|on|due)$") || $"{takes["description"]}".Contains("yyyy", StringComparison.OrdinalIgnoreCase) ? DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Regex.IsMatch(name, "(?i)(time|at)$") ? "18:00" : Regex.IsMatch(name, "(?i)id$") ? Guid.NewGuid().ToString() : "Made up",
            _ => null,
        };
    }
}
