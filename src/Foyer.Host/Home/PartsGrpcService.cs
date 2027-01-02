using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
internal sealed class PartsGrpcService(HomeDbContext db, SignIns signIns, PartsStore parts, LettingIn letting, PersonDirectory people, ChangingPeople changing, ModuleSet modules, ISettings settings, TimeProvider clock) : PartsService.PartsServiceBase
{
    public override async Task<ListPartsResponse> ListParts(ListPartsRequest request, ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var all = await parts.AllAsync(context.CancellationToken);
        var response = new ListPartsResponse();
        foreach (var info in modules.Known.Where(m => all.ContainsKey(m.Id)))
        {
            var open = await parts.StateAsync(info.Id, user, ct: context.CancellationToken) != PartState.Hidden;
            if (open || user.IsAdult()) response.Parts.Add(await ToContractAsync(info, all[info.Id], open, context));
        }

        return response;
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePartResponse> UpdatePart(UpdatePartRequest request, ServerCallContext context)
    {
        var info = modules.Known.FirstOrDefault(m => m.Id == request.Id);
        if (info is { NoChildren: true } && request is { HasAdultsOnly: true, AdultsOnly: false }) throw RpcErrors.Invalid("who", $"{info.Name} isn't ready for children yet.");
        if (request is { HasOn: true, On: true } && info is not null && (await parts.AllAsync(context.CancellationToken)).GetValueOrDefault(info.Id) is { Withheld: true }) throw RpcErrors.FailedPrecondition(HomeMay.WithheldSays);
        // Whoever closes it is known by then, and so kept in.
        var me = await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
        // Who can open it changes with it, so nobody becomes somebody else meanwhile, or is removed: that locks the person and then the part, and this the other way round.
        await using var turn = await changing.BeginAsync(context.CancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        await PersonDirectory.OneAtATimeAsync(db, context.CancellationToken);
        await signIns.MustSayAsync(me, context.GetHttpContext().User, context.CancellationToken);
        if (info is not null && (await parts.AllAsync(context.CancellationToken)).GetValueOrDefault(info.Id) is { LetInOnly: true } now
            && (request.HasLetInOnly && !request.LetInOnly || request.HasAdultsOnly && request.AdultsOnly != now.AdultsOnly))
        {
            if (!LettingIn.MayChange(now, await letting.AdultsInAsync(info.Id, context.CancellationToken), me.Id)) throw RpcErrors.Invalid("who", $"Only an adult who's in {info.Name} can open it to others.");
        }

        if (info is null || !await parts.SetAsync(info.Id, request.HasOn ? request.On : null, request.HasAdultsOnly ? request.AdultsOnly : null, request.HasLetInOnly ? request.LetInOnly : null, me.Id, context.CancellationToken, db => turn.StillMineAsync(db, context.CancellationToken))) throw RpcErrors.NotFound("Part");
        return new UpdatePartResponse { Part = await ToContractAsync(info, (await parts.AllAsync(context.CancellationToken))[info.Id], await parts.StateAsync(info.Id, context.GetHttpContext().User, ct: context.CancellationToken) != PartState.Hidden, context) };
    }

    private async Task<Part> ToContractAsync(ModuleInfo info, PartStatus p, bool open, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var nobody = p.LetInOnly && (await letting.AdultsInAsync(p.Id, ct)).Count == 0;
        return new Part
        {
        Id = info.Id, Name = info.Name, About = info.About, On = p.On, AdultsOnly = p.AdultsOnly, LetInOnly = p.LetInOnly, NobodyIn = nobody, YoursToEnter = p.LetInOnly && !open && letting.MayEnter(user), NoChildren = info.NoChildren, Withheld = p.Withheld, Open = open, Answering = p.SeenAt is { } seen && clock.GetUtcNow() - seen <= PartSettings.SilenceOf(settings),
            Changes = { p.LetInOnly && open && user.IsAdult() ? (await letting.ChangesAsync(p.Id, ct)).Select(c => new AccessChange { Who = c.Who, By = c.ByWhom, Allowed = c.Allowed, At = Timestamp.FromDateTimeOffset(c.At) }) : [] },
        };
    }
}
