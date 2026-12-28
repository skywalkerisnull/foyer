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
internal sealed class AccessGrpcService(HomeDbContext db, SignIns signIns, PersonDirectory people, PartsStore parts, LettingIn letting, ModuleSet modules, TimeProvider clock, ChangingPeople changing) : AccessService.AccessServiceBase
{
    public override async Task<GetPersonAccessResponse> GetPersonAccess(GetPersonAccessRequest request, ServerCallContext context) =>
        new() { Access = await ReadAsync(await FindAsync(request.PersonId, context), context) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePersonAccessResponse> UpdatePersonAccess(UpdatePersonAccessRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var person = await FindAsync(request.PersonId, context);
        var all = await parts.AllAsync(ct);
        var adult = IsAdult(person);
        // What each is without anything said.
        var usual = modules.Known.Where(m => all.ContainsKey(m.Id)).SelectMany(m => (m.Permissions ?? []).Select(p => (p.Id, On: PartRules.Has(p, adult, null))).Prepend((m.Id, On: PartRules.MayOpen(all[m.Id], true, adult, null)))).ToDictionary(x => x.Id, x => x.On);
        foreach (var what in request.Changes.Keys)
        {
            if (!usual.ContainsKey(what)) throw RpcErrors.Invalid("changes", $"There's nothing called '{what}' to allow.");
        }

        // Only what differs is kept: the rest goes on following the part's own starting point, and them if they grow up.
        if (modules.Known.FirstOrDefault(m => m.NoChildren && !adult && request.Changes.Any(c => c.Key == m.Id && c.Value)) is { } closed) throw RpcErrors.Invalid("changes", $"{closed.Name} isn't ready for children yet.");
        // Before the transaction: it has one of its own.
        var me = await MeAsync(context);
        await using var turn = await changing.BeginAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // While nobody says who they are: a yes given to a person without a sign-in would be the next one's to have it.
        await PersonDirectory.OneAtATimeAsync(db, ct);
        await signIns.MustSayAsync(me, context.GetHttpContext().User, ct);
        person = await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == person.Id, ct) ?? throw RpcErrors.NotFound("Person");
        var stranger = await StrangerAsync(person, ct);
        await CheckLettingInAsync(person, me, adult, stranger, request.Changes, context);
        foreach (var (what, allowed) in request.Changes)
        {
            if (stranger is not null && allowed)
            {
                // Even back to what's usual: they'd be taking off what was closed to the one they say they are.
                if (person.Id == me.Id) throw RpcErrors.Invalid("changes", "Another adult has to say who you are first.");
                if (!usual[what]) throw RpcErrors.Invalid("changes", stranger);
                await db.PersonAccess.Where(a => a.PersonId == person.Id && a.What == what).ExecuteDeleteAsync(ct);
                continue;
            }

            // Not seen signing in, what's usual for them is only a guess: what was said is kept.
            // Nor is a no to a part ever dropped: it holds if the part is opened wider.
            if (person.SignedInAsAdult is not null && usual[what] == allowed && (allowed || !all.ContainsKey(what)))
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
        return new UpdatePersonAccessResponse { Access = await ReadAsync(person, context) };
    }

    /// <summary>Parts that open only to those let in, one change at a time: two adults can't both leave.</summary>
    private async Task CheckLettingInAsync(PersonEntity person, PersonEntity me, bool adult, string? stranger, IDictionary<string, bool> changes, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        foreach (var id in changes.Keys.Select(w => w.Split('.')[0]).Distinct().Order(StringComparer.Ordinal))
        {
            if (!await db.Database.SqlQuery<bool>($"""SELECT let_in_only AS "Value" FROM home.parts WHERE id = {id} FOR UPDATE""").AsAsyncEnumerable().FirstOrDefaultAsync(ct)) continue;
            var name = modules.Known.First(m => m.Id == id).Name;
            var adults = await letting.AdultsInAsync(id, ct);
            var opens = changes.TryGetValue(id, out var said) ? said : (bool?)null;
            if (!adults.Contains(me.Id) && !(person.Id == me.Id && opens == true && letting.MayEnter(context.GetHttpContext().User)))
            {
                throw RpcErrors.Invalid("changes", adults.Count == 0 ? $"Nobody is in {name} yet. The server's settings say who may let themselves in." : $"Only an adult who's in {name} can change who else is.");
            }
            else if (opens == true && (stranger is not null || person.SignedInAsAdult is null))
            {
                throw RpcErrors.Invalid("changes", stranger ?? $"{person.Name} hasn't signed in yet. Let them in once they have.");
            }
            else if (opens == false && adult && adults is [var last] && last == person.Id)
            {
                throw RpcErrors.Invalid("changes", $"Someone has to stay in {name}. Let another adult in first.");
            }

            if (opens is { } now) await letting.NoteAsync(id, person.Name, me.Name, now, clock.GetUtcNow(), ct);
        }
    }

    /// <summary>Why they can be given nothing beyond what anyone new has, when they can't (ADR-0014): nobody has signed in as them, or only by their own word.</summary>
    private async Task<string?> StrangerAsync(PersonEntity person, CancellationToken ct) =>
        person.Subject is null ? $"{person.Name} hasn't signed in yet. Let them do more once they have."
        : await db.SignIns.AnyAsync(s => s.PersonId == person.Id && s.Unconfirmed, ct) ? $"{person.Name} has yet to be confirmed. Say that it's them first." : null;

    private Task<PersonEntity> MeAsync(ServerCallContext context) =>
        people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);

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

    private async Task<PersonAccess> ReadAsync(PersonEntity person, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var byAdult = context.GetHttpContext().User.IsAdult();
        var me = await MeAsync(context);
        var said = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == person.Id).ToDictionaryAsync(a => a.What, a => a.Allowed, ct);
        var adult = IsAdult(person);
        var all = await parts.AllAsync(ct);
        var (yours, hidden) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var part in all.Values.Where(p => byAdult && p.On))
        {
            var adults = part.LetInOnly ? await letting.AdultsInAsync(part.Id, ct) : [];
            if (LettingIn.MayChange(part, adults, me.Id) || person.Id == me.Id && letting.MayEnter(context.GetHttpContext().User)) yours.Add(part.Id);
            // Who's in is for those who are.
            else if (person.Id != me.Id) hidden.Add(part.Id);
        }

        if (person.SignedInAsAdult is null || await StrangerAsync(person, ct) is not null) yours.ExceptWith(all.Values.Where(p => p.LetInOnly).Select(p => p.Id));
        if (!adult) yours.ExceptWith(modules.Known.Where(m => m.NoChildren).Select(m => m.Id));
        return new PersonAccess
        {
            PersonId = person.Id.ToString(), Seen = person.SignedInAsAdult is not null,
            Parts =
            {
                modules.Known.Where(m => all.TryGetValue(m.Id, out var p) && p.On && !hidden.Contains(m.Id)).Select(m => new PartAccess
                {
                    Id = m.Id, Name = m.Name, Open = PartRules.MayOpen(all[m.Id], true, adult, said), AdultsOnly = all[m.Id].AdultsOnly && !adult, LetInOnly = all[m.Id].LetInOnly, YoursToChange = yours.Contains(m.Id), Closed = !said.GetValueOrDefault(m.Id, true),
                    // They're told there's a part to be let in to, and not what's in it.
                    Permissions = { (all[m.Id].LetInOnly && person.Id == me.Id && !PartRules.MayOpen(all[m.Id], true, adult, said) ? [] : m.Permissions ?? []).Select(p => new PermissionAccess { Id = p.Id, Title = p.Title, Description = p.Description, Allowed = PartRules.Has(p, adult, said) }) },
                }),
            },
        };
    }
}
