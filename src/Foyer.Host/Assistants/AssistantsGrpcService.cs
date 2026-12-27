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
                store.Names.OrderBy(n => n.Value, StringComparer.CurrentCultureIgnoreCase).Select(n => new Assistant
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

    public override async Task<AnswerAssistantAskResponse> AnswerAssistantAsk(AnswerAssistantAskRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id)) throw RpcErrors.NotFound("Question");
        await store.AnswerAsync(id, await MeAsync(context), request.Yes, request.LookOnly, request.Hours, context.CancellationToken);
        return new();
    }

    public override async Task<ListAssistantActivityResponse> ListAssistantActivity(ListAssistantActivityRequest request, ServerCallContext context) => new()
    {
        Acts =
        {
            (await store.ActsAsync(await MeAsync(context), context.CancellationToken)).Select(a => new AssistantAct
            {
                AssistantName = store.NameOf(a.Assistant), PartName = store.PartName(a.Part), Tool = tools.Find(a.Tool)?.Title ?? a.Tool, Outcome = (AssistantOutcome)a.Outcome, At = a.At.ToTimestamp(),
            }),
        },
    };

    private async Task<Guid> MeAsync(ServerCallContext context)
    {
        var signIn = PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.FailedPrecondition("This sign-in doesn't say who it is.");
        return (await people.EnsureAsync(signIn, context.CancellationToken)).Id;
    }
}
