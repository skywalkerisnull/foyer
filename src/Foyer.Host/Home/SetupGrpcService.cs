using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Setting Foyer up (ADR-0026). It reads what's there and keeps only what an adult said of a step.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class SetupGrpcService(HomeDbContext db, PersonDirectory people, PartsStore parts, PartsGateway gateway, ModuleSet modules, ISettings settings, IZones zones, TimeProvider clock) : SetupService.SetupServiceBase
{
    public override async Task<GetSetupResponse> GetSetup(GetSetupRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var asked = gateway.SetupAsync(user, ct);
        var on = await parts.AllAsync(ct);
        var names = await db.People.AsNoTracking().OrderBy(p => p.Role).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Name).ToListAsync(ct);
        var town = await db.WeatherPlace.AsNoTracking().Select(p => p.Town).FirstOrDefaultAsync(ct);
        var said = await db.SetupSteps.AsNoTracking().GroupJoin(db.People, s => s.PersonId, p => p.Id, (s, p) => new { s, p }).SelectMany(x => x.p.DefaultIfEmpty(), (x, p) => new { x.s.Id, x.s.State, x.s.At, By = p!.Name })
            .ToDictionaryAsync(s => s.Id, s => new SetupSaid((SetupState)s.State, s.By ?? "", s.At), StringComparer.Ordinal, ct);
        var facts = new SetupFacts([.. modules.InOrder(modules.Known, m => m.Id, settings, Whom.Home).Where(m => on.GetValueOrDefault(m.Id) is { On: true }).Select(m => SetupRules.Plain(m).Name)], names, town ?? "", Zones.Place(zones.Home.Id));
        return SetupRules.Of(facts, await asked, said);
    }

    public override async Task<UpdateSetupStepResponse> UpdateSetupStep(UpdateSetupStepRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        // Only what's asked of this home just now: nothing else is kept, and a part's own rules say who may see its steps.
        Contracts.Home.V1.SetupStep Find(GetSetupResponse setup) => setup.Areas.SelectMany(a => a.Steps).FirstOrDefault(s => s.Id == request.Id) ?? throw RpcErrors.NotFound("Step");
        if (SetupRules.Refuses(Find(await GetSetup(new(), context)), request.State) is { } no) throw RpcErrors.Invalid("state", no);
        if (request.State == SetupState.Unspecified)
        {
            await db.SetupSteps.Where(s => s.Id == request.Id).ExecuteDeleteAsync(ct);
        }
        else
        {
            var me = await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), ct);
            await db.UpsertAsync(new SetupStepEntity { Id = request.Id, State = (short)request.State, PersonId = me.Id, At = clock.GetUtcNow() }, ct);
        }

        return new() { Step = Find(await GetSetup(new(), context)) };
    }
}
