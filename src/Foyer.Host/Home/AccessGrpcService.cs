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
        var now = (await ReadAsync(person, ct)).Parts.SelectMany(p => p.Permissions.Select(m => (m.Id, On: m.Allowed, Fixed: false)).Prepend((p.Id, On: p.Open, Fixed: p.AdultsOnly))).ToDictionary(x => x.Id);
        foreach (var (what, allowed) in request.Changes)
        {
            if (!now.TryGetValue(what, out var current)) throw RpcErrors.Invalid("changes", $"There's nothing called '{what}' to allow.");
            if (current.Fixed && allowed) throw RpcErrors.Invalid("changes", $"'{what}' is for adults only. Open it to children in Settings first.");
        }

        // Only what changes is kept: the rest goes on following the part's own starting point.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (what, allowed) in request.Changes.Where(c => now[c.Key].On != c.Value && !now[c.Key].Fixed))
        {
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

    private async Task<PersonAccess> ReadAsync(PersonEntity person, CancellationToken ct)
    {
        var said = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
        // Someone who hasn't signed in yet: as they're described.
        var adult = person.SignedInAsAdult ?? person.Role == (short)HouseholdRole.Adult;
        var all = await parts.AllAsync(ct);
        return new PersonAccess
        {
            PersonId = person.Id.ToString(),
            Parts =
            {
                modules.Known.Where(m => all.TryGetValue(m.Id, out var p) && p.On).Select(m => new PartAccess
                {
                    Id = m.Id, Name = m.Name, Open = PartRules.MayOpen(all[m.Id], true, adult, said), AdultsOnly = all[m.Id].AdultsOnly && !adult,
                    Permissions = { (m.Permissions ?? []).Select(p => new PermissionAccess { Id = p.Id, Title = p.Title, Description = p.Description, Allowed = PartRules.Has(p, adult, said) }) },
                }),
            },
        };
    }
}
