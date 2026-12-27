using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>What each person may open and do (ADR-0007). PartRules decides; this shows it and keeps what adults say.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class AccessGrpcService(HomeDbContext db, PersonDirectory people, PartsStore parts, ModuleSet modules, TimeProvider clock) : AccessService.AccessServiceBase
{
    public override async Task<GetPersonAccessResponse> GetPersonAccess(GetPersonAccessRequest request, ServerCallContext context) =>
        new() { Access = await ReadAsync(await FindAsync(request.PersonId, context), context.CancellationToken) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePersonAccessResponse> UpdatePersonAccess(UpdatePersonAccessRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var person = await FindAsync(request.PersonId, context);
        var all = await parts.AllAsync(ct);
        var adult = IsAdult(person);
        // What each is without anything said.
        var usual = modules.Known.Where(m => all.ContainsKey(m.Id)).SelectMany(m => (m.Permissions ?? []).Select(p => (p.Id, On: PartRules.Has(p, adult, null))).Prepend((m.Id, On: true))).ToDictionary(x => x.Id, x => x.On);
        var closed = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id && !a.Allowed).Select(a => a.What).ToListAsync(ct);
        foreach (var (what, allowed) in request.Changes)
        {
            if (!usual.ContainsKey(what)) throw RpcErrors.Invalid("changes", $"There's nothing called '{what}' to allow.");
            if (allowed && !adult && all.GetValueOrDefault(what) is { AdultsOnly: true } && !closed.Contains(what)) throw RpcErrors.Invalid("changes", $"'{what}' is for adults only. Open it to children in Settings first.");
        }

        // Only what differs is kept: the rest goes on following the part's own starting point, and them if they grow up.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (what, allowed) in request.Changes)
        {
            // Not seen signing in, what's usual for them is only a guess: what was said is kept.
            if (person.SignedInAsAdult is not null && usual[what] == allowed)
            {
                await db.PersonAccess.Where(a => a.PersonId == person.Id && a.What == what).ExecuteDeleteAsync(ct);
                continue;
            }

            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO home.person_access (person_id, what, allowed, updated_at) VALUES ({person.Id}, {what}, {allowed}, {clock.GetUtcNow()})
                ON CONFLICT (person_id, what) DO UPDATE SET allowed = excluded.allowed, updated_at = excluded.updated_at
                """, ct);
        }

        await transaction.CommitAsync(ct);
        parts.Forget();
        return new UpdatePersonAccessResponse { Access = await ReadAsync(person, ct) };
    }

    private async Task<PersonEntity> FindAsync(string id, ServerCallContext context)
    {
        var signIn = PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household.");
        if (id == "me") return await people.EnsureAsync(signIn, context.CancellationToken);
        var person = Guid.TryParse(id, out var key) ? await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == key, context.CancellationToken) : null;
        if (person?.Subject != signIn.Subject && !context.GetHttpContext().User.IsAdult()) throw RpcErrors.PermissionDenied("Only adults can see what someone else can do.");
        return person ?? throw RpcErrors.NotFound("Person");
    }

    /// <summary>Someone who hasn't signed in yet: as they're described.</summary>
    private static bool IsAdult(PersonEntity person) => person.SignedInAsAdult ?? person.Role == (short)HouseholdRole.Adult;

    private async Task<PersonAccess> ReadAsync(PersonEntity person, CancellationToken ct)
    {
        var said = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
        var adult = IsAdult(person);
        var all = await parts.AllAsync(ct);
        return new PersonAccess
        {
            PersonId = person.Id.ToString(), Seen = person.SignedInAsAdult is not null,
            Parts =
            {
                modules.Known.Where(m => all.TryGetValue(m.Id, out var p) && p.On).Select(m => new PartAccess
                {
                    Id = m.Id, Name = m.Name, Open = PartRules.MayOpen(all[m.Id], true, adult, said), AdultsOnly = all[m.Id].AdultsOnly && !adult, Closed = !said.GetValueOrDefault(m.Id, true),
                    Permissions = { (m.Permissions ?? []).Select(p => new PermissionAccess { Id = p.Id, Title = p.Title, Description = p.Description, Allowed = PartRules.Has(p, adult, said) }) },
                }),
            },
        };
    }
}
