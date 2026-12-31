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
internal sealed class LumenCalls(ToolSet tools, IEnumerable<McpServerTool> offered, AssistantStore record, AssistantProof proof, LumenParts parts, IReadOnlyList<IModule> catalogue, HomeClient home, ISettings settings, IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext!;

    /// <summary>What it may use in these parts: none that reaches outside Foyer, which could carry something out, none a draft would lose the answer of, and none its part keeps from it.</summary>
    public IReadOnlyList<McpServerTool> In(IReadOnlyList<ModuleInfo> open) =>
        [.. offered.Where(t => tools.Find(t.ProtocolTool.Name) is { Outside: false, ForItsAnswer: false } facts && open.Any(p => p.Id == facts.Part) && Of(facts.Part)?.MayUse(facts.Name, settings) != false)];

    private ILumen? Of(string part) => catalogue.FirstOrDefault(m => m.Info.Id == part) as ILumen;

    /// <summary>One it may use now, asked afresh: a part can be turned off or closed to them while an answer is written, or a draft waits.</summary>
    public async Task<(ToolFacts Facts, McpServerTool Tool)?> FindAsync(string name, CancellationToken ct) =>
        In(await parts.ForAsync(Http.User, null, ct)).FirstOrDefault(t => t.ProtocolTool.Name == name) is { } tool ? (tools.Find(name)!, tool) : null;

    /// <returns>Whether it worked, what it said, and whether the part answered at all.</returns>
    public async Task<(bool Worked, string Text, bool Reached)> RunAsync(Guid person, ToolFacts facts, McpServerTool tool, JsonObject arguments, CancellationToken ct)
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
            return (result.IsError != true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)), true);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (false, Explain(e, out var reached), reached);
        }
        finally
        {
            // It happened, whether or not anyone still wants the answer.
            await record.RecordAsync(person, AssistantStore.Lumen, facts, outcome, CancellationToken.None);
        }
    }

    /// <summary>What a change would do: its part's words when it has some, and under them all it's given.</summary>
    public async Task<(string? Says, string Wrong, bool Reached)> SaysAsync(ToolFacts facts, McpServerTool tool, JsonObject arguments, DraftWords words, CancellationToken ct)
    {
        try
        {
            var asks = await TheirsAsync(facts, arguments, ct);
            if (Of(facts.Part) is { } part && await part.RefuseAsync(Http.RequestServices, await parts.WithRightsAsync(Http.User, ct), facts.Name, Elements(arguments), asks, ct) is { } refused) return (null, "Not suggested. " + refused, true);
            var says = words.For(tool.ProtocolTool, arguments, asks, out var wrong, facts);
            return (says, wrong, true);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, "Not suggested. " + Explain(e, out var reached), reached);
        }
    }

    /// <summary>What a draft would do now, with everything it's about looked up again. Null when it can't be done any more; not reached when that can't be told.</summary>
    public async Task<(string? Says, bool Reached)> NowAsync(Guid person, ToolFacts facts, McpServerTool tool, JsonObject arguments, IReadOnlyList<Lookup> lookups, CancellationToken ct)
    {
        var words = new DraftWords();
        foreach (var lookup in lookups)
        {
            if (await FindAsync(lookup.Tool, ct) is not var (looks, runs) || looks.Changes) return (null, false);
            var (worked, found, reached) = await RunAsync(person, looks, runs, lookup.Arguments, ct);
            if (!reached) return (null, false);
            if (worked) words.Learn(lookup, Outgoing.Json(found), looks);
        }

        var (says, _, answered) = await SaysAsync(facts, tool, arguments, words, ct);
        return (says, answered);
    }

    /// <summary>The part's own words for this call, or null when it has none.</summary>
    private async Task<string?> TheirsAsync(ToolFacts facts, JsonObject arguments, CancellationToken ct)
    {
        if (facts.AsksFirst?.Says is null) return null;
        var (methods, ask) = ToolSet.Says(Http.RequestServices, facts, Elements(arguments).AsReadOnly(), ct);
        return await AsAllowedAsync(facts.Part, methods, ask);
    }

    public Task HeldAsync(Guid person, ToolFacts facts, CancellationToken ct) => record.RecordAsync(person, AssistantStore.Lumen, facts, AssistantActEntity.Held, ct);

    /// <summary>Search, or what's waiting, in the parts it may look in, now and when the answer began, and no others. Marked as an assistant's all the way to the parts, so what they do to answer never asks another model.</summary>
    public async Task<string> AcrossAsync(string? words, Outgoing going, CancellationToken ct)
    {
        var open = (await parts.ForAsync(Http.User, null, ct)).Select(p => p.Id).Where(going.Has).ToHashSet(StringComparer.Ordinal);
        // None named would be every part.
        if (open.Count == 0) return """{"found":[],"notAnswering":[]}""";
        try
        {
            var (found, missing) = words is null
                ? await AsAllowedAsync(AssistantProof.Home, ["ListAttention"], () => home.AttentionAsync(ct, open)) is var a ? (a.Items, a.UnavailableParts) : default
                : await AsAllowedAsync(AssistantProof.Home, ["Search"], () => home.SearchAsync(words, ct, open)) is var s ? (s.Hits, s.UnavailableParts) : default;
            return new JsonObject
            {
                ["found"] = new JsonArray([.. found.Where(f => open.Contains(f.Part)).Select(f => new JsonObject { ["part"] = f.Part, ["title"] = f.Title, ["detail"] = f.Detail, ["path"] = f.Path })]),
                ["notAnswering"] = new JsonArray([.. missing.Where(open.Contains).Select(m => (JsonNode)m)]),
            }.ToJsonString();
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Explain(e, out _);
        }
    }

    private static string Explain(Exception e, out bool reached)
    {
        var known = McpSetup.Explain(e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e);
        reached = known is not null;
        return known ?? "That didn't work: the part may not be answering just now.";
    }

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
