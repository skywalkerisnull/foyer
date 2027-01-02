using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Household.V1;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Npgsql;

namespace Mise.Server.Household;

/// <summary>
/// Finds the caller's person, making a new one when their sign-in has none. Never somebody already here by
/// their name: they'd have that person's allergies and votes. An adult moves the sign-in there instead.
/// </summary>
public sealed class PersonDirectory(MiseDbContext db, IPeople foyer, TimeProvider clock, ISettings settings)
{
    /// <summary>One at a time across requests and instances, for whatever says who somebody is.</summary>
    public const string Turn = "mise.claim-person";

    /// <summary>The OIDC subject of a sign-in, or null when it carries none.</summary>
    public static string? SubjectOf(ClaimsPrincipal user) => PersonClaims.Read(user)?.Subject;

    /// <summary>The caller's person, created when needed. Idempotent.</summary>
    public async Task<PersonEntity> EnsureCallerAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var signIn = PersonClaims.Read(user) ?? throw RpcErrors.PermissionDenied("Sign in again.");
        var linked = await db.People.FirstOrDefaultAsync(p => p.Subject == signIn.Subject, ct);
        if (linked is { HomePersonId: not null }) return linked;
        var me = await foyer.MeAsync(user, ct);
        // Foyer's link waits for a call that isn't in the middle of something: linking takes a transaction of its own.
        if (linked is not null && (me is null || db.Database.CurrentTransaction is not null)) return linked;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AddAsync(signIn, me, ct);
            }
            catch (DbUpdateException ex) when (attempt < 3 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // A parent saved a person with the same name meanwhile, or another instance linked this
                // sign-in: start again from what's stored now.
                db.ChangeTracker.Clear();
                if (await db.People.FirstOrDefaultAsync(p => p.Subject == signIn.Subject, ct) is { } winner) return winner;
            }
        }
    }

    /// <summary>
    /// The person this sign-in has; else the one Foyer says they are, under whatever sign-in that was before; else a new one. Called by what Foyer calls them, so they have the one name in both.
    /// </summary>
    private async Task<PersonEntity> AddAsync(SignIn signIn, HomePerson? me, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // So two first sign-ins can't take the same person.
        await db.TakeTurnAsync(Turn, ct);

        var people = await db.People.ToListAsync(ct);
        var theirs = me is null ? null : people.FirstOrDefault(p => p.HomePersonId == me.Id);
        var now = clock.GetUtcNow();
        var shown = signIn.DisplayName.Length > 200 ? signIn.DisplayName[..200] : signIn.DisplayName;
        if (people.FirstOrDefault(p => p.Subject == signIn.Subject) is { } mine)
        {
            if (mine.HomePersonId is null && me is not null && theirs is null)
            {
                mine.HomePersonId = me.Id;
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return mine;
        }

        if (theirs is not null)
        {
            // Their sign-in has another subject now: their allergies, days out and votes are still theirs.
            (theirs.Subject, theirs.SubjectName, theirs.UpdatedAt) = (signIn.Subject, shown, now);
            await db.SaveChangesAsync(ct);
            // A vote is kept by the subject it was cast under, as the version before reads it.
            // Made one from two, they may have two votes on a meal: one stays, as a subject has one.
            var subject = signIn.Subject;
            await db.MealVotes.Where(v => v.PersonId == theirs.Id && v.VoterSubject != subject
                && db.MealVotes.Any(o => o.EntryId == v.EntryId && (o.VoterSubject == subject || (o.PersonId == theirs.Id && string.Compare(o.VoterSubject, v.VoterSubject) < 0))))
                .ExecuteDeleteAsync(ct);
            await db.MealVotes.Where(v => v.PersonId == theirs.Id && v.VoterSubject != subject).ExecuteUpdateAsync(u => u.SetProperty(v => v.VoterSubject, subject), ct);
            await transaction.CommitAsync(ct);
            return theirs;
        }

        var name = PersonClaims.NewName(me?.Name ?? signIn.FirstName, people.Select(p => p.NameKey).ToHashSet());
        var person = new PersonEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            NameKey = PeopleRules.NameKey(name),
            Role = (short)signIn.Role,
            Portion = PeopleRules.DefaultPortion(signIn.Role, settings),
            AvatarColour = (short)PeopleRules.NextColour(people.Select(p => (int)p.AvatarColour)),
            Subject = signIn.Subject,
            SubjectName = shown,
            HomePersonId = me?.Id,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.People.Add(person);
        await db.SaveChangesAsync(ct);
        // Votes this sign-in cast before it had a person now count as theirs.
        await db.MealVotes.Where(v => v.VoterSubject == signIn.Subject && v.PersonId == null)
            .ExecuteUpdateAsync(u => u.SetProperty(v => v.PersonId, person.Id), ct);
        await transaction.CommitAsync(ct);
        return person;
    }
}
