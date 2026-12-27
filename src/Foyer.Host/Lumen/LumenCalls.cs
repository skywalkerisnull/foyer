using System.Text.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Assistants;
using Foyer.Host.Data;
using Foyer.Host.Home;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Foyer.Host.Lumen;

/// <summary>
/// Runs a part's tools for Lumen as the person asking, the way <c>/mcp</c> does: with their own token, and with proof of which methods the tool names
/// (<see cref="AssistantProof"/>), so one that says it only looks can't do more. Each run is in the assistants' record (ADR-0006), without what was in it.
/// </summary>
internal sealed class LumenCalls(ToolSet tools, IEnumerable<McpServerTool> offered, AssistantStore record, AssistantProof proof, LumenParts parts, HomeClient home, IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext!;

    /// <summary>What it may use in these parts: none that reaches outside Foyer, which could carry something out.</summary>
    public IReadOnlyList<McpServerTool> In(IReadOnlyList<ModuleInfo> open) =>
        [.. offered.Where(t => tools.Find(t.ProtocolTool.Name) is { Outside: false } facts && open.Any(p => p.Id == facts.Part))];

    /// <summary>One it may use now, asked afresh: a part can be turned off or closed to them while an answer is written, or a draft waits.</summary>
    public async Task<(ToolFacts Facts, McpServerTool Tool)?> FindAsync(string name, CancellationToken ct) =>
        In(await parts.ForAsync(Http.User, ct)).FirstOrDefault(t => t.ProtocolTool.Name == name) is { } tool ? (tools.Find(name)!, tool) : null;

    public async Task<(bool Worked, string Text)> RunAsync(Guid person, ToolFacts facts, McpServerTool tool, JsonObject arguments, CancellationToken ct)
    {
        var outcome = AssistantActEntity.Failed;
        try
        {
            // A tool is only ever asked with a server beside it. This one is never spoken to.
            await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null), new McpServerOptions(), null, Http.RequestServices);
            var call = new CallToolRequestParams { Name = facts.Name, Arguments = Elements(arguments) };
            var context = new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest { Method = RequestMethods.ToolsCall }, call) { Services = Http.RequestServices };
            var result = await AsAllowedAsync(facts.Part, facts.Methods, async () => await tool.InvokeAsync(context, ct));
            if (result.IsError != true) outcome = AssistantActEntity.Done;
            return (result.IsError != true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (false, Explain(e));
        }
        finally
        {
            // It happened, whether or not anyone still wants the answer.
            await record.RecordAsync(person, AssistantStore.Lumen, facts, outcome, CancellationToken.None);
        }
    }

    /// <summary>What a change would do, in its part's words when it has some.</summary>
    public async Task<(string? Says, string Wrong)> SaysAsync(ToolFacts facts, JsonObject arguments, DraftWords words, CancellationToken ct)
    {
        try
        {
            if (await TheirsAsync(facts, arguments, ct) is { } theirs) return (theirs, "");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, "Not suggested. " + Explain(e));
        }

        return (words.For(arguments, out var wrong), wrong);
    }

    /// <summary>The part's own words for this call, or null when it has none.</summary>
    public async Task<string?> TheirsAsync(ToolFacts facts, JsonObject arguments, CancellationToken ct)
    {
        if (facts.AsksFirst?.Says is null) return null;
        var (methods, ask) = ToolSet.Says(Http.RequestServices, facts, Elements(arguments).AsReadOnly(), ct);
        return await AsAllowedAsync(facts.Part, methods, ask);
    }

    public Task HeldAsync(Guid person, ToolFacts facts, CancellationToken ct) => record.RecordAsync(person, AssistantStore.Lumen, facts, AssistantActEntity.Held, ct);

    /// <summary>Search, or what's waiting, in the parts it may look in, now and when the answer began, and no others.</summary>
    public async Task<string> AcrossAsync(string? words, Outgoing going, CancellationToken ct)
    {
        var open = (await parts.ForAsync(Http.User, ct)).Select(p => p.Id).Where(going.Has).ToHashSet(StringComparer.Ordinal);
        try
        {
            var (found, missing) = words is null
                ? await home.AttentionAsync(ct) is var a ? (a.Items, a.UnavailableParts) : default
                : await home.SearchAsync(words, ct) is var s ? (s.Hits, s.UnavailableParts) : default;
            return new JsonObject
            {
                ["found"] = new JsonArray([.. found.Where(f => open.Contains(f.Part)).Select(f => new JsonObject { ["part"] = f.Part, ["title"] = f.Title, ["detail"] = f.Detail, ["path"] = f.Path })]),
                ["notAnswering"] = new JsonArray([.. missing.Where(open.Contains).Select(m => (JsonNode)m)]),
            }.ToJsonString();
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Explain(e);
        }
    }

    private static string Explain(Exception e) => McpSetup.Explain(e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e) ?? "That didn't work: the part may not be answering just now.";

    private static Dictionary<string, JsonElement> Elements(JsonObject arguments) => arguments.ToDictionary(a => a.Key, a => JsonSerializer.SerializeToElement(a.Value));

    private async Task<T> AsAllowedAsync<T>(string part, IReadOnlyList<string> methods, Func<Task<T>> act)
    {
        Http.Items[AssistantCall.Item] = proof.Make(await AccessTokenHandler.TokenAsync(Http) ?? throw new ApiUnauthorizedException(), part, methods);
        try
        {
            return await act();
        }
        finally
        {
            Http.Items.Remove(AssistantCall.Item);
        }
    }
}
