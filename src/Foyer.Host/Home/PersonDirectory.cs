using Foyer.Host.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Links a sign-in to its person as it arrives: the oldest unlinked person with the same first name who may ever sign in, else a new one.</summary>
public sealed class PersonDirectory(HomeDbContext db, HouseholdRecords records, TimeProvider clock)
{
    // One at a time, so two first sign-ins can't take the same person or the same new name.
    private const long ClaimLock = 0x466f7965_50656f70; // "FoyePeop"

    /// <summary>Until the transaction ends. Asked for before reading who there is.</summary>
    internal static Task OneAtATimeAsync(HomeDbContext db, CancellationToken ct) => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({ClaimLock})", ct);

    public async Task<PersonEntity> EnsureAsync(SignIn signIn, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OneAtATimeAsync(db, ct);
        var people = await db.People.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var person = people.FirstOrDefault(p => p.Subject == signIn.Subject);
        if (person is null)
        {
            var now = clock.GetUtcNow();
            person = people.FirstOrDefault(p => p.Subject is null && !p.NeverSignsIn && PeopleRules.NameKey(PeopleRules.FirstWord(p.Name)) == PeopleRules.NameKey(signIn.FirstName));
            if (person is null)
            {
                var name = PeopleRules.NewName(signIn.FirstName, people.Select(p => p.NameKey).ToHashSet());
                person = new PersonEntity
                {
                    Id = Guid.CreateVersion7(), Name = name, NameKey = PeopleRules.NameKey(name), Role = (short)(signIn.IsAdult ? 1 : 2),
                    Colour = PeopleRules.NextColour(people.Select(p => p.Colour)), CreatedAt = now,
                };
                db.People.Add(person);
            }

            person.Subject = signIn.Subject;
            person.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
        }

        if (person.SignedInAsAdult != signIn.IsAdult)
        {
            var changed = person.SignedInAsAdult is not null;
            person.SignedInAsAdult = signIn.IsAdult;
            await db.SaveChangesAsync(ct);
            // Let in as an adult, they aren't as a child, nor the other way: someone says so again.
            if (changed) await db.Database.ExecuteSqlAsync($"DELETE FROM home.person_access WHERE person_id = {person.Id} AND allowed AND position('.' in what) = 0", ct);
        }

        await records.WriteAsync(person, signIn, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return person;
    }

    /// <summary>A failure is logged and never stops anyone signing in: they'd only be missing their name and colour.</summary>
    internal static Task ClaimOnSignInAsync(TokenValidatedContext context) => ClaimAsync(context.HttpContext.RequestServices, context.Principal!, context.HttpContext.RequestAborted);

    /// <summary>The same when the provider has said again who they are, without their signing in.</summary>
    internal static async Task ClaimAsync(IServiceProvider services, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        // Roles are added to the session's principal later, so ask for them now.
        var user = await services.GetRequiredService<Microsoft.AspNetCore.Authentication.IClaimsTransformation>().TransformAsync(principal);
        try
        {
            if (!user.IsMember())
            {
                // No longer one of the household: their phones hear nothing more, and nothing of theirs is read or shown.
                if (PeopleRules.Read(user)?.Subject is { } gone)
                {
                    var db = services.GetRequiredService<HomeDbContext>();
                    await db.PushDevices.Where(d => d.Enabled && db.People.Any(p => p.Id == d.PersonId && p.Subject == gone))
                        .ExecuteUpdateAsync(d => d.SetProperty(x => x.Enabled, false), CancellationToken.None);
                    // So nothing is told them from now on (Notifier.MayOpen). Coming back, someone lets them in again, as when an adult comes back a child.
                    await db.People.Where(p => p.Subject == gone).ExecuteUpdateAsync(p => p.SetProperty(x => x.SignedInAsAdult, (bool?)null), CancellationToken.None);
                    await db.Notices.Where(n => db.People.Any(p => p.Id == n.PersonId && p.Subject == gone)).ExecuteDeleteAsync(CancellationToken.None);
                    await db.Database.ExecuteSqlAsync($"DELETE FROM home.person_access WHERE person_id IN (SELECT id FROM home.people WHERE subject = {gone}) AND allowed AND position('.' in what) = 0", CancellationToken.None);
                    if (await db.People.Where(p => p.Subject == gone).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(CancellationToken.None) is { } them)
                    {
                        await services.GetRequiredService<Connections.ConnectionStore>().RemoveAsync(Connections.ConnectionStore.Microsoft365, them);
                        await db.Calendars.Where(c => c.PersonId == them).ExecuteDeleteAsync(CancellationToken.None);
                    }
                }

                return;
            }

            if (PeopleRules.Read(user) is not { } signIn) return;
            var person = await services.GetRequiredService<PersonDirectory>().EnsureAsync(signIn, ct);
            // What their phones may be told goes by the latest sign-in.
            await services.GetRequiredService<HomeDbContext>().PushDevices.Where(d => d.PersonId == person.Id && d.IsAdult != signIn.IsAdult)
                .ExecuteUpdateAsync(d => d.SetProperty(x => x.IsAdult, signIn.IsAdult), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<PersonDirectory>>().LogWarning(ex, "Couldn't link a sign-in to a person.");
        }
    }
}
