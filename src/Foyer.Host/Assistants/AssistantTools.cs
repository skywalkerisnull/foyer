using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Foyer.Host.Parts;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>How an assistant finds what there is, asks its person for it, and gets on with what it was let do. None of them can say yes.</summary>
[McpServerToolType]
internal sealed class AssistantTools(AssistantStore store, ToolSet tools, ModuleSet modules, PartsStore parts, IHttpContextAccessor accessor)
{
    public const string Use = "use_tool", Check = "check_on_call";
    private HttpContext Http => accessor.HttpContext!;

    [McpServerTool(Name = "my_access", Title = "What I may use", ReadOnly = true, OpenWorld = false)]
    [Description("The parts of Foyer this person has, and what they've let you do in each: nothing yet, look, or look and change. Start here.")]
    public async Task<string> Access(CancellationToken ct)
    {
        var grants = await store.GrantsAsync(Http.User, ct);
        var lines = new List<string>();
        foreach (var (id, name, about) in modules.Known.Select(m => (m.Id, m.Name, m.About)).Append((AssistantProof.Home, store.PartName(AssistantProof.Home), "Their notifications")))
        {
            if (id != AssistantProof.Home && await parts.StateAsync(id, Http.User, ct: ct) == PartState.Hidden) continue;
            lines.Add($"{id}: {name} ({about}). {(grants.TryGetValue(id, out var change) ? change ? "You may look and change." : "You may look." : "Not allowed yet.")}");
        }

        return string.Join("\n", lines);
    }

    [McpServerTool(Name = "ask_for_access", Title = "Ask for access", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Asks this person to let you use a part. They answer in Foyer, not here: give them the link you get back. Ask only for what the task needs, and for change only when you have to change something.")]
    public async Task<string> Ask([Description("Its id, from my_access.")] string part, [Description("True to change things there, not only look.")] bool change = false, CancellationToken ct = default)
    {
        if (part != AssistantProof.Home && (modules.Known.All(m => m.Id != part) || await parts.StateAsync(part, Http.User, ct: ct) == PartState.Hidden)) throw new McpException("There's no such part: check my_access.");
        if ((await store.GrantsAsync(Http.User, ct)).TryGetValue(part, out var may) && (may || !change)) return "You may already.";
        if (await store.PersonAsync(Http.User, ct) is not { } person) throw new McpException(AssistantCalls.NobodyHere);
        var ask = await store.AskAsync(person, Http.User.FindFirst(Roles.AssistantClaim)!.Value, part, change, null, null, null, ct) ?? throw new McpException(AssistantCalls.TooMany);
        return $"Asked. They answer at {AssistantCalls.Link(Http)} within the hour. Once they have, my_access says so. (Question {ask.Id})";
    }

    [McpServerTool(Name = "find_tools", Title = "Find a tool", ReadOnly = true, OpenWorld = false)]
    [Description("Finds tools by what they do, in every part this person has, including those you may not use yet. Each comes with what it needs; one that isn't in your own list is called through use_tool.")]
    public async Task<string> Find([Description("A word or two: \"shopping\", \"plan meal\". Leave out for all their names.")] string? words = null, CancellationToken ct = default)
    {
        var grants = await store.GrantsAsync(Http.User, ct);
        var all = AssistantCalls.Open(Http).Where(t => tools.Find(t.ProtocolTool.Name) is { Free: false }).ToList();
        var asked = (words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (asked.Length == 0) return string.Join("\n", all.GroupBy(t => tools.Find(t.ProtocolTool.Name)!.Part).Select(g => $"{g.Key}: {string.Join(", ", g.Select(t => t.ProtocolTool.Name))}"));
        var found = all.Select(t => (Tool: t.ProtocolTool, Score: asked.Sum(w => (t.ProtocolTool.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ? 2 : 0) + ($"{t.ProtocolTool.Title} {t.ProtocolTool.Description}".Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0))))
            .Where(t => t.Score > 0).OrderByDescending(t => t.Score).Take(8).ToList();
        return found.Count == 0 ? "Nothing found. Leave the words out for every tool's name." : JsonSerializer.Serialize(found.Select(f => (f.Tool, Facts: tools.Find(f.Tool.Name)!)).Select(f => new
        {
            name = f.Tool.Name, part = f.Facts.Part, allowed = AssistantCalls.Allows(grants, f.Facts), asksFirst = f.Facts.AsksFirst is not null, changes = f.Facts.Changes, description = f.Tool.Description, input = f.Tool.InputSchema,
        }));
    }

    [McpServerTool(Name = Use, Title = "Use a tool", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Calls a tool found with find_tools that isn't in your own list. The same rules hold as for calling it directly.")]
    public string UseTool([Description("Its name.")] string name, [Description("What it needs, by name.")] Dictionary<string, JsonElement>? arguments = null) => throw new UnreachableException($"{name} {arguments}");

    [McpServerTool(Name = Check, Title = "Check on a held call", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("After a call was held for the person's yes: says whether they've answered, and once it's yes, does it and gives you its answer. Don't make the call again; ask after it here.")]
    public string CheckOn([Description("The id you were given.")] string callId) => throw new UnreachableException(callId);
}
