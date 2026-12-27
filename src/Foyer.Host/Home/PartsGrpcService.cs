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
        return new ListPartsResponse
        {
            Parts = { modules.Known.Where(m => all.TryGetValue(m.Id, out var p) && (user.IsAdult() || (p.On && PartRules.MayOpen(p, user)))).Select(m => ToContract(m, all[m.Id])) },
        };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePartResponse> UpdatePart(UpdatePartRequest request, ServerCallContext context)
    {
        var info = modules.Known.FirstOrDefault(m => m.Id == request.Id);
        if (info is null || !await parts.SetAsync(info.Id, request.HasOn ? request.On : null, request.HasAdultsOnly ? request.AdultsOnly : null, context.CancellationToken)) throw RpcErrors.NotFound("Part");
        return new UpdatePartResponse { Part = ToContract(info, (await parts.AllAsync(context.CancellationToken))[info.Id]) };
    }

    private Part ToContract(ModuleInfo info, PartStatus p) => new()
    {
        Id = info.Id, Name = info.Name, About = info.About, On = p.On, AdultsOnly = p.AdultsOnly, Answering = p.SeenAt is { } seen && clock.GetUtcNow() - seen <= PartRules.Silence,
    };
}
