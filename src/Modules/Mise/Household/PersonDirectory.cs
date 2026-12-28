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
    // Serialises claiming across requests and instances, so one sign-in can't become two people.
    private const long ClaimLock = 0x4d697365_50656f70; // "MisePeop"

    /// <summary>The OIDC subject of a sign-in, or null when it carries none.</summary>
    public static string? SubjectOf(ClaimsPrincipal user) => PersonClaims.Read(user)?.Subject;

    /// <summary>The caller's person, created when needed. Idempotent.</summary>
    public async Task<PersonEntity> EnsureCallerAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var signIn = PersonClaims.Read(user) ?? throw RpcErrors.PermissionDenied("Sign in again.");
        if (await db.People.FirstOrDefaultAsync(p => p.Subject == signIn.Subject, ct) is { } linked) return linked;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AddAsync(signIn, (await foyer.MeAsync(user, ct))?.Name ?? signIn.FirstName, ct);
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

    /// <param name="called">What Foyer calls them, so they have the one name in both.</param>
    private async Task<PersonEntity> AddAsync(SignIn signIn, string called, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({ClaimLock})", ct);

        var people = await db.People.ToListAsync(ct);
        if (people.FirstOrDefault(p => p.Subject == signIn.Subject) is { } linked)
        {
            await transaction.CommitAsync(ct);
            return linked;
        }

        var now = clock.GetUtcNow();
        var name = PersonClaims.NewName(called, people.Select(p => p.NameKey).ToHashSet());
        var person = new PersonEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            NameKey = PeopleRules.NameKey(name),
            Role = (short)signIn.Role,
            Portion = PeopleRules.DefaultPortion(signIn.Role, settings),
            AvatarColour = (short)PeopleRules.NextColour(people.Select(p => (int)p.AvatarColour)),
            Subject = signIn.Subject,
            SubjectName = signIn.DisplayName.Length > 200 ? signIn.DisplayName[..200] : signIn.DisplayName,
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
