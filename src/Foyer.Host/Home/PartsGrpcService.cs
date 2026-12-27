using Foyer.Contracts.Home.V1;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
public sealed class PartsGrpcService(PartsStore parts, ModuleSet modules, TimeProvider clock) : PartsService.PartsServiceBase
{
    public override async Task<ListPartsResponse> ListParts(ListPartsRequest request, ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var all = await parts.AllAsync(context.CancellationToken);
        var response = new ListPartsResponse();
        foreach (var info in modules.Known.Where(m => all.ContainsKey(m.Id)))
        {
            var open = await parts.StateAsync(info.Id, user, ct: context.CancellationToken) != PartState.Hidden;
            if (open || user.IsAdult()) response.Parts.Add(ToContract(info, all[info.Id], open));
        }

        return response;
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePartResponse> UpdatePart(UpdatePartRequest request, ServerCallContext context)
    {
        var info = modules.Known.FirstOrDefault(m => m.Id == request.Id);
        if (info is null || !await parts.SetAsync(info.Id, request.HasOn ? request.On : null, request.HasAdultsOnly ? request.AdultsOnly : null, context.CancellationToken)) throw RpcErrors.NotFound("Part");
        return new UpdatePartResponse { Part = ToContract(info, (await parts.AllAsync(context.CancellationToken))[info.Id], await parts.StateAsync(info.Id, context.GetHttpContext().User, ct: context.CancellationToken) != PartState.Hidden) };
    }

    private Part ToContract(ModuleInfo info, PartStatus p, bool open) => new()
    {
        Id = info.Id, Name = info.Name, About = info.About, On = p.On, AdultsOnly = p.AdultsOnly, Open = open, Answering = p.SeenAt is { } seen && clock.GetUtcNow() - seen <= PartRules.Silence,
    };
}
