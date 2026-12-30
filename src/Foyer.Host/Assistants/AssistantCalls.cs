using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Data;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Foyer.Host.Assistants;

/// <summary>
/// Every tool call goes through here: is it allowed, does it wait for a yes, and what's recorded. What it lets through carries proof of it
/// (<see cref="AssistantProof"/>), without which no part answers an assistant.
/// </summary>
internal sealed class AssistantCalls(ToolSet tools, AssistantStore store, AssistantProof proof, IZones zones, TimeProvider clock, IHttpContextAccessor accessor)
{
    public const string NobodyHere = "Foyer doesn't know whose assistant you are. They need to open Foyer in a browser and sign in there first.";
    private const string OpenItem = "foyer.assistant-tools";
    private HttpContext Http => accessor.HttpContext!;

    /// <summary>The tools of the parts this person can open, allowed or not.</summary>
    public static IReadOnlyList<McpServerTool> Open(HttpContext http) => http.Items[OpenItem] as IReadOnlyList<McpServerTool> ?? [];
    public static void SetOpen(HttpContext http, IReadOnlyList<McpServerTool> open) => http.Items[OpenItem] = open;

    public static bool Allows(IReadOnlyDictionary<string, bool> grants, ToolFacts tool) => tool.Free || (grants.TryGetValue(tool.Part, out var change) && (change || !tool.Changes));

    /// <summary>Where the person answers.</summary>
    public static string Link(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}/assistants";

    public async Task<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> context, CancellationToken ct)
    {
        var (name, arguments) = (context.Params.Name, context.Params.Arguments ?? new Dictionary<string, JsonElement>());
        if (name == AssistantTools.Check) return await CheckAsync(context, Text(arguments, "callId"), ct);
        if (name == AssistantTools.Use)
        {
            name = Text(arguments, "name");
            arguments = arguments.TryGetValue("arguments", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()) : [];
            if (name is AssistantTools.Use or AssistantTools.Check) throw new McpException("Call that one directly.");
        }

        return await RunAsync(context, name, arguments, ct);
    }

    private async Task<CallToolResult> RunAsync(RequestContext<CallToolRequestParams> context, string name, IDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        var (tool, runs, person, assistant) = await AllowedAsync(name, ct);
        if (tool.AsksFirst is not null)
        {
            // Their yes may come an hour on: it's to the time it has now.
            var filled = tool.Filled(runs.ProtocolTool, Node(arguments), clock.GetUtcNow(), await zones.OfAsync(Http.User, ct), ownId: false).ToDictionary(a => a.Key, a => JsonSerializer.SerializeToElement(a.Value));
            if (!McpSetup.LeavesOut(runs.ProtocolTool, filled) && await SaysAsync(tool, runs, filled, ct) is { } says) return await HoldAsync(person, assistant, tool, filled, says, ct);
        }

        return await DoAsync(context, tool, runs, person, assistant, arguments, ct);
    }

    private async Task<(ToolFacts Tool, McpServerTool Runs, Guid Person, string Assistant)> AllowedAsync(string name, CancellationToken ct)
    {
        // One of a part they can't open is no tool at all.
        if (tools.Find(name) is not { } tool || Open(Http).FirstOrDefault(t => t.ProtocolTool.Name == name) is not { } runs) throw new McpException($"Unknown tool: '{name}'");
        if (await store.PersonAsync(Http.User, ct) is not { } person) throw new McpException(NobodyHere);
        var assistant = Http.User.FindFirst(Roles.AssistantClaim)!.Value;
        if (Allows(await store.GrantsAsync(Http.User, ct), tool)) return (tool, runs, person, assistant);
        await store.RecordAsync(person, assistant, tool, AssistantActEntity.Refused, ct);
        throw new McpException($"They haven't let you do that in {store.PartName(tool.Part)}. Call ask_for_access with part \"{tool.Part}\"{(tool.Changes ? " and change true" : "")}, and give them the link.");
    }

    private async Task<CallToolResult> HoldAsync(Guid person, string assistant, ToolFacts tool, IDictionary<string, JsonElement> arguments, string says, CancellationToken ct)
    {
        var ask = await store.AskAsync(person, assistant, tool.Part, true, tool, JsonSerializer.Serialize(arguments), says, ct);
        await store.RecordAsync(person, assistant, tool, AssistantActEntity.Held, ct);
        return Say($"Held: this needs their yes each time, at {Link(Http)} {store.Within}. Tell them, then call {AssistantTools.Check} with callId \"{ask.Id}\". Don't make this call again.");
    }

    private async Task<CallToolResult> DoAsync(RequestContext<CallToolRequestParams> context, ToolFacts tool, McpServerTool runs, Guid person, string assistant, IDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        var outcome = AssistantActEntity.Failed;
        try
        {
            if (McpSetup.LeavesOut(runs.ProtocolTool, arguments)) throw new McpException(McpSetup.CantRead);
            context.Params = new CallToolRequestParams { Name = tool.Name, Arguments = arguments };
            var result = await AsAllowedAsync(tool.Part, tool.Methods, async () => await runs.InvokeAsync(context, ct));
            if (result.IsError != true) outcome = AssistantActEntity.Done;
            return result;
        }
        finally
        {
            // It happened, whether or not anyone is still waiting for the answer.
            if (tool.Class != typeof(AssistantTools)) await store.RecordAsync(person, assistant, tool, outcome, CancellationToken.None);
        }
    }

    private async Task<CallToolResult> CheckAsync(RequestContext<CallToolRequestParams> context, string id, CancellationToken ct)
    {
        const string Ran = "That call has run already. Look at how things are now rather than doing it again.";
        if (await store.PersonAsync(Http.User, ct) is not { } whose) throw new McpException(NobodyHere);
        if (!Guid.TryParse(id, out var key) || await store.AskedAsync(key, whose, Http.User.FindFirst(Roles.AssistantClaim)!.Value, ct) is not { Tool: { } name } ask) throw new McpException("There's no such call.");
        switch (ask.State)
        {
            case AssistantAskEntity.No: return Say("They said no. It wasn't done.");
            case AssistantAskEntity.Done: return Say(Ran);
            case AssistantAskEntity.Failed: return Say("They said yes, and it didn't work. Look at how things are now, and make the call again if it's still wanted.");
        }

        if (store.RanOut(ask)) return Say("It ran out before it was done. Ask them, and make the call again if they still want it.");
        if (ask.State == AssistantAskEntity.Waiting) return Say($"Still waiting for their answer at {Link(Http)}.");

        // Everything that could stop it comes before their yes is used up.
        var (tool, runs, person, assistant) = await AllowedAsync(name, ct);
        var arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(store.ArgumentsOf(ask) ?? throw new McpException("Foyer can't read that call any more. Make it again.")) ?? [];
        var says = tool.AsksFirst is null ? null : await SaysAsync(tool, runs, arguments, ct);
        if (says is not null && says != store.SaysOf(ask))
        {
            // They said yes to something else: a thing renamed since, a list that has grown.
            await store.LetGoAsync(ask, ct);
            var again = await HoldAsync(person, assistant, tool, arguments, says, ct);
            return Say("What it would do has changed since they said yes, so it wasn't done. " + again.Content.OfType<TextContentBlock>().First().Text);
        }

        if (!await store.TakeAsync(ask, ct)) return Say(Ran);
        var worked = false;
        try
        {
            var result = await DoAsync(context, tool, runs, person, assistant, arguments, ct);
            worked = result.IsError != true;
            return result;
        }
        finally
        {
            if (!worked) await store.DidntWorkAsync(ask);
        }
    }

    /// <summary>What the person is asked: the part's own words when it has some, and under them all the call was given. Null when it needn't ask. Never the assistant's words for it.</summary>
    private async Task<string?> SaysAsync(ToolFacts tool, McpServerTool runs, IDictionary<string, JsonElement> arguments, CancellationToken ct)
    {
        string? theirs = null;
        if (tool.AsksFirst!.Says is not null)
        {
            var (methods, ask) = ToolSet.Says(Http.RequestServices, tool, arguments.AsReadOnly(), ct);
            theirs = await AsAllowedAsync(tool.Part, methods, ask);
            if (theirs is null) return null;
        }

        return new DraftWords(unnamed: true, longest: 20_000).For(runs.ProtocolTool, Node(arguments), theirs, out var wrong, tool) ?? throw new McpException(wrong);
    }

    private static JsonObject Node(IDictionary<string, JsonElement> arguments) => new(arguments.Select(a => KeyValuePair.Create(a.Key, JsonNode.Parse(a.Value.GetRawText()))));

    private async Task<T> AsAllowedAsync<T>(string part, IReadOnlyList<string> methods, Func<Task<T>> act)
    {
        Http.Items[AssistantCall.Item] = proof.Make((await AccessTokenHandler.TokenAsync(Http))!, part, methods);
        try
        {
            return await act();
        }
        finally
        {
            Http.Items.Remove(AssistantCall.Item);
        }
    }

    private static string Text(IDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new McpException($"Say {name}.");

    private static CallToolResult Say(string text) => new() { Content = [new TextContentBlock { Text = text }] };
}
