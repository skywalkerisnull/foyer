using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// The household's own tables beside <c>home.people</c> (ADR-0014). Somebody's membership says what they are here, together with their sign-in (<see cref="Auth.PlaceHere"/>); <see cref="PersonEntity.Role"/> goes by it.
/// </summary>
public sealed class HouseholdRecords(HomeDbContext db, TimeProvider clock)
{
    /// <summary>
    /// As a server starts: the household, and whatever is missing for the people already here. The version before may have added people
    /// without it, so it's done at every start and not once in a migration. Of a person's own row only the role can change, to what their membership says: it's what the pages show.
    /// </summary>
    /// <returns>The one home there is. With a second it fails, and Foyer doesn't start: what it begins as it starts would all be done in the first.</returns>
    public async Task<Guid> FillAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // No home is known yet, and containers start together.
        await db.TakeInstallationsTurnAsync("home.begin", ct);
        if (!await db.Households.AnyAsync(ct)) db.Households.Add(new HouseholdEntity { Id = Guid.CreateVersion7(), Name = "Home", CreatedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        if (await db.Households.CountAsync(ct) > 1) throw new InvalidOperationException("There's more than one home in this database, and Foyer can't hold a second yet.");
        var home = await TheOneAsync(ct);
        using var here = CurrentHome.Be(home);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        foreach (var person in await db.People.ToListAsync(ct)) await WriteAsync(person, null, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return home;
    }

    private Task<Guid> TheOneAsync(CancellationToken ct) => db.Households.OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).Select(h => h.Id).FirstAsync(ct);

    /// <summary>One person's place and sign-in, to be saved with whatever else is being saved.</summary>
    public async Task WriteAsync(PersonEntity person, SignIn? signIn, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var household = CurrentHome.Id;
        if (await db.Memberships.FindAsync([household, person.Id], ct) is not { } membership) db.Memberships.Add(new MembershipEntity { HouseholdId = household, PersonId = person.Id, Kind = KindOf(person), CreatedAt = now, UpdatedAt = now });
        // No sign-in changes what an adult said they are (SignIns.SayKindAsync).
        else if (membership.Kind != MembershipEntity.Guest) person.Role = membership.Kind;

        var kept = await db.SignIns.FirstOrDefaultAsync(s => s.PersonId == person.Id, ct);
        var idIsTaken = signIn is { ObjectId: not null } && kept is not { ObjectId: not null } && await db.SignIns.AnyAsync(s => s.Issuer == signIn.Issuer && s.ObjectId == signIn.ObjectId && s.PersonId != person.Id, ct);
        if (SignInOf(person, kept, signIn, idIsTaken, now) is { } known && kept is null) db.SignIns.Add(known);
    }

    /// <summary>What somebody new here is: as they signed in, or what the adult who added them said.</summary>
    public static short KindOf(PersonEntity person) => person.SignedInAsAdult switch { true => MembershipEntity.Adult, false => MembershipEntity.Child, null => person.Role };

    /// <summary>
    /// The sign-in a person is known by, with what this one adds: who vouches for it and its lasting id, each once and never replaced. Null for
    /// someone who has none.
    /// </summary>
    /// <param name="idIsTaken">Another person's sign-in has that lasting id already: it isn't written twice.</param>
    public static SignInEntity? SignInOf(PersonEntity person, SignInEntity? kept, SignIn? signIn, bool idIsTaken, DateTimeOffset now)
    {
        if (person.Subject is null) return kept;
        kept ??= new SignInEntity { Id = Guid.CreateVersion7(), PersonId = person.Id, Subject = person.Subject, LinkedAt = now };
        if (signIn?.Issuer is null || signIn.Subject != kept.Subject) return kept;
        kept.Issuer ??= signIn.Issuer;
        if (kept.Issuer == signIn.Issuer && !idIsTaken) kept.ObjectId ??= signIn.ObjectId;
        return kept;
    }
}
