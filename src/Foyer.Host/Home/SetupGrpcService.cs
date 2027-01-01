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
internal sealed class SetupGrpcService(HomeDbContext db, PersonDirectory people, PartsStore parts, PartsGateway gateway, ModuleSet modules, LettingIn letting, ISettings settings, IZones zones, IConfiguration configuration, TimeProvider clock) : SetupService.SetupServiceBase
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
        var me = PeopleRules.Read(user)?.Subject;
        var signedIn = await db.People.AsNoTracking().Where(p => p.Subject != null && (p.Subject == me || p.Role == 1)).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Name, Mine = p.Subject == me, Told = db.PushDevices.Any(d => d.PersonId == p.Id && d.Enabled) }).ToListAsync(ct);
        if (signedIn.FirstOrDefault(p => p.Mine) is { } mine)
        {
            foreach (var own in await db.SetupOwnSteps.AsNoTracking().Where(s => s.PersonId == mine.Id).ToListAsync(ct)) said[own.Id] = new(SetupState.NotForUs, mine.Name, own.At);
        }

        var whom = Whom.Person(user);
        var look = $"{settings.Get(HouseSettings.Clock, whom)} hour clock, {settings.Get(HouseSettings.Theme, whom) switch { "light" => "light", "dark" => "dark", _ => "light or dark as your phone is" }}";
        var yours = new SetupMine(signedIn.Any(p => p.Mine && p.Told), [.. signedIn.Where(p => !p.Mine && !p.Told).Select(p => p.Name)], look, ServersOwn.Names(configuration, RunsFoyer.Key, user), clock.GetUtcNow(), TimeSpan.FromDays(settings.Get(HomeSettings.BackupsAsked)));
        var facts = new SetupFacts([.. modules.InOrder(modules.Known, m => m.Id, settings, Whom.Home).Where(m => on.GetValueOrDefault(m.Id) is { On: true }).Select(m => SetupRules.Plain(m).Name)], names, town ?? "", Zones.Place(zones.Home.Id));
        return SetupRules.Of(facts, await asked, said, yours, await ClosedAsync(on, user, signedIn.FirstOrDefault(p => p.Mine)?.Id, ct));
    }

    /// <summary>The parts that are on and aren't asked anything for this adult, as they haven't been let in.</summary>
    private async Task<IReadOnlyList<SetupClosed>> ClosedAsync(IReadOnlyDictionary<string, PartStatus> on, System.Security.Claims.ClaimsPrincipal user, Guid? me, CancellationToken ct)
    {
        List<SetupClosed> closed = [];
        foreach (var part in modules.InOrder(modules.Known, m => m.Id, settings, Whom.Home).Where(m => on.GetValueOrDefault(m.Id) is { On: true, LetInOnly: true }))
        {
            if (await parts.StateAsync(part.Id, user, ct: ct) != PartState.Hidden) continue;
            closed.Add(new(part, (await letting.AdultsInAsync(part.Id, ct)).Count == 0, letting.MayEnter(user), me is { } id ? $"/people/{id}#access" : "/settings/apps"));
        }

        return closed;
    }

    public override async Task<UpdateSetupStepResponse> UpdateSetupStep(UpdateSetupStepRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        // Only what's asked of this home just now: nothing else is kept, and a part's own rules say who may see its steps.
        Contracts.Home.V1.SetupStep Find(GetSetupResponse setup) => setup.Areas.SelectMany(a => a.Steps).FirstOrDefault(s => s.Id == request.Id) ?? throw RpcErrors.NotFound("Step");
        if (SetupRules.Refuses(Find(await GetSetup(new(), context)), request.State) is { } no) throw RpcErrors.Invalid("state", no);
        if (request.Id == SetupRules.Phone)
        {
            var me = await MeAsync(context);
            if (request.State == SetupState.NotForUs) await db.UpsertAsync(new SetupOwnStepEntity { PersonId = me, Id = request.Id, At = clock.GetUtcNow() }, ct);
            else await db.SetupOwnSteps.Where(s => s.PersonId == me && s.Id == request.Id).ExecuteDeleteAsync(ct);
        }
        else if (request.State == SetupState.Unspecified) await db.SetupSteps.Where(s => s.Id == request.Id).ExecuteDeleteAsync(ct);
        else await db.UpsertAsync(new SetupStepEntity { Id = request.Id, State = (short)request.State, PersonId = await MeAsync(context), At = clock.GetUtcNow() }, ct);

        return new() { Step = Find(await GetSetup(new(), context)) };
    }

    private async Task<Guid> MeAsync(ServerCallContext context) =>
        (await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken)).Id;
}
