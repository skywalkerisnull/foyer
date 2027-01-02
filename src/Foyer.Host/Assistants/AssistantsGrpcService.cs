using Foyer.Host.Auth;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.Assistants;

/// <summary>A person's word on their assistants. No tool names these methods, so no assistant can call them.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class AssistantsGrpcService(AssistantStore store, ToolSet tools, PersonDirectory people) : AssistantsService.AssistantsServiceBase
{
    public override async Task<ListAssistantsResponse> ListAssistants(ListAssistantsRequest request, ServerCallContext context)
    {
        var grants = (await store.GrantsOfAsync(await MeAsync(context), context.CancellationToken)).ToLookup(g => g.Assistant);
        return new ListAssistantsResponse
        {
            Assistants =
            {
                store.Names.Concat(grants.Where(g => !store.Names.ContainsKey(g.Key)).Select(g => KeyValuePair.Create(g.Key, store.NameOf(g.Key)))).OrderBy(n => n.Value, StringComparer.CurrentCultureIgnoreCase).Select(n => new Assistant
                {
                    Id = n.Key, Name = n.Value,
                    Grants = { grants[n.Key].OrderBy(g => g.Part, StringComparer.Ordinal).Select(g => new AssistantGrant { Part = g.Part, PartName = store.PartName(g.Part), MayChange = g.MayChange, Until = g.Until?.ToTimestamp() }) },
                }),
            },
        };
    }

    public override async Task<RemoveAssistantAccessResponse> RemoveAssistantAccess(RemoveAssistantAccessRequest request, ServerCallContext context)
    {
        await store.RemoveAsync(await MeAsync(context), request.AssistantId, request.Part.Length == 0 ? null : request.Part, context.CancellationToken);
        return new();
    }

    public override async Task<ListAssistantAsksResponse> ListAssistantAsks(ListAssistantAsksRequest request, ServerCallContext context) => new()
    {
        Asks =
        {
            (await store.WaitingAsync(await MeAsync(context), context.CancellationToken)).Select(a => new AssistantAsk
            {
                Id = a.Id.ToString(), AssistantId = a.Assistant, AssistantName = store.NameOf(a.Assistant), Part = a.Part, PartName = store.PartName(a.Part), Change = a.Change,
                Call = a.Tool is null ? "" : tools.Find(a.Tool)?.Title ?? a.Tool, Says = store.SaysOf(a) ?? "", AskedAt = a.AskedAt.ToTimestamp(), RunsOutAt = a.RunsOutAt.ToTimestamp(),
            }),
        },
    };

    [FreshSometimes(FreshFor.Assistant)]
    public override async Task<AnswerAssistantAskResponse> AnswerAssistantAsk(AnswerAssistantAskRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id)) throw RpcErrors.NotFound("Question");
        // A no takes nothing but the no.
        if (request.Yes || request.LookOnly) Freshness.Must(context, FreshFor.Assistant);
        await store.AnswerAsync(id, await MeAsync(context), request.Yes, request.LookOnly, request.HasHours ? request.Hours : null, context.CancellationToken);
        return new();
    }

    public override async Task<ListAssistantActivityResponse> ListAssistantActivity(ListAssistantActivityRequest request, ServerCallContext context)
    {
        if (request.PageSize is < 0 or > 100) throw RpcErrors.Invalid("page_size", "Ask for 1 to 100.");
        long? before = request.PageToken.Length == 0 ? null : long.TryParse(request.PageToken, System.Globalization.CultureInfo.InvariantCulture, out var from) ? from : throw RpcErrors.Invalid("page_token", "That isn't from a page before.");
        var most = request.PageSize == 0 ? 50 : request.PageSize;
        var acts = await store.ActsAsync(await MeAsync(context), request.Looks, before, most + 1, context.CancellationToken);
        return new()
        {
            Acts =
            {
                acts.Take(most).Select(a => new AssistantAct
                {
                    AssistantName = store.NameOf(a.Assistant), PartName = store.PartName(a.Part), Tool = tools.Find(a.Tool)?.Title ?? a.Tool, Outcome = (AssistantOutcome)a.Outcome, At = a.At.ToTimestamp(),
                }),
            },
            NextPageToken = acts.Count > most ? acts[most - 1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "",
        };
    }

    private async Task<Guid> MeAsync(ServerCallContext context)
    {
        var signIn = PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.FailedPrecondition("This sign-in doesn't say who it is.");
        return (await people.EnsureAsync(signIn, context.CancellationToken)).Id;
    }
}
