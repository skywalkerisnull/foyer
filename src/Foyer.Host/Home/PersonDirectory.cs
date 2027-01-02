using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Finds the person a sign-in is, by <see cref="SignInRules"/>, and keeps what's known of it up to date.</summary>
public sealed class PersonDirectory(HomeDbContext db, HouseholdRecords records, PartsStore parts, IZones zones, TimeProvider clock)
{
    /// <summary>Until the transaction ends, so two first sign-ins can't take the same person or the same new name. Asked for before reading who there is.</summary>
    internal static Task OneAtATimeAsync(HomeDbContext db, CancellationToken ct) => db.TakeTurnAsync("home.people", ct);

    /// <summary>By the home's own clock.</summary>
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zones.Home).DateTime);

    /// <summary>Whose it is, changing nothing. Asked, they choose among those who could be them, in the order the People page has them.</summary>
    public async Task<(SignInAnswer Answer, IReadOnlyList<PersonEntity> CouldBe)> LookAsync(SignIn signIn, CancellationToken ct)
    {
        var (answer, _, people, over) = await WhoseAsync(signIn, db.People.AsNoTracking(), ct);
        if (answer != SignInAnswer.Asks) return (answer, []);
        // Not one of two being made one: what's theirs is half way between them. Still asked, though they may be all there was, so that an adult looks at whoever says they're new.
        var half = await db.Merges.Where(m => db.People.Any(p => p.Id == m.OtherId)).Select(m => new { m.PersonId, m.OtherId }).ToListAsync(ct);
        return (answer, [.. people.Where(p => SignInRules.CouldBe(p, signIn.IsAdult) && !over.Contains(p.Id) && !half.Exists(m => m.PersonId == p.Id || m.OtherId == p.Id)).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)]);
    }

    /// <summary>Their person: the one they're known as, or a new one when there's nobody they could be. Someone who has yet to say who they are is refused.</summary>
    public async Task<PersonEntity> EnsureAsync(SignIn signIn, CancellationToken ct) => await FindAsync(signIn, false, ct) ?? throw RpcErrors.FailedPrecondition(NotYet);

    public const string NotYet = "Foyer doesn't know this sign-in yet. Open Foyer in a browser and say who you are.";

    /// <summary>The same, and null for one who has yet to say who they are, or whose subject is somebody else's.</summary>
    /// <param name="signingIn">
    /// They're signing in this moment, so theirs is the latest subject there is. Otherwise a session from before Foyer was registered afresh would
    /// write its own back, and two would go on changing it in turn.
    /// </param>
    public async Task<PersonEntity?> FindAsync(SignIn signIn, bool signingIn, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OneAtATimeAsync(db, ct);
        var (answer, id, people, _) = await WhoseAsync(signIn, db.People, ct);
        if (answer is SignInAnswer.Asks or SignInAnswer.Refused || answer == SignInAnswer.Moved && !signingIn) return null;
        var today = Today;
        // As it's saved now: what the request knew of it may be a moment old. Somebody whose place here is over is never given it back by asking.
        var place = await db.Memberships.AsNoTracking().FirstOrDefaultAsync(m => m.PersonId == id, ct);
        if (answer != SignInAnswer.New && (place is null || place.EndsOn < today)) return null;
        var adult = signIn.IsAdult && place is null or { Kind: MembershipEntity.Adult };
        var changed = false;
        var person = answer == SignInAnswer.New ? await AddAsync(signIn.FirstName, signIn.IsAdult, people, ct) : people.First(p => p.Id == id);
        if (person.Subject != signIn.Subject)
        {
            // New, or known by their lasting id under another subject.
            person.Subject = signIn.Subject;
            person.UpdatedAt = clock.GetUtcNow();
            if (await db.SignIns.FirstOrDefaultAsync(s => s.PersonId == person.Id, ct) is { } kept) kept.Subject = signIn.Subject;
            await db.SaveChangesAsync(ct);
            changed = true;
        }

        if (person.SignedInAsAdult != adult)
        {
            var before = person.SignedInAsAdult is not null;
            person.SignedInAsAdult = adult;
            await db.SaveChangesAsync(ct);
            // Let in as an adult, they aren't as a child, nor the other way: someone says so again.
            if (before) await db.PersonAccess.Where(a => a.PersonId == person.Id && a.Allowed && !a.What.Contains(".")).ExecuteDeleteAsync(ct);
        }

        await records.WriteAsync(person, signIn, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // What was read a moment ago knows them by the old one, or not at all.
        if (changed) parts.Forget();
        return person;
    }

    /// <summary>
    /// The first adult of a home that runs Foyer for itself, with Foyer's own accounts: whoever has shown that the server is theirs. They're the adult of that name who's here with no sign-in, as when a
    /// home has come from another Foyer, or else somebody new. Done twice it's the same person.
    /// </summary>
    internal async Task FirstAsync(SignIn signIn, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OneAtATimeAsync(db, ct);
        var (people, today) = (await db.People.ToListAsync(ct), Today);
        var adults = await db.Memberships.Where(m => m.Kind == MembershipEntity.Adult && (m.EndsOn == null || m.EndsOn >= today)).Select(m => m.PersonId).ToListAsync(ct);
        // Nobody has an account yet, so a sign-in by one is from a first try that was cut short before the account was saved: it opens nothing, and its place is for whoever is first now.
        var cut = await db.SignIns.Where(s => s.Issuer == signIn.Issuer).Select(s => s.PersonId).ToListAsync(ct);
        var person = people.FirstOrDefault(p => p.Subject == signIn.Subject)
            ?? people.FirstOrDefault(p => (p.Subject is null || cut.Contains(p.Id)) && !p.NeverSignsIn && p.NameKey == PeopleRules.NameKey(signIn.FirstName) && adults.Contains(p.Id))
            ?? await AddAsync(signIn.FirstName, true, people, ct);
        (person.Subject, person.SignedInAsAdult, person.UpdatedAt) = (signIn.Subject, true, clock.GetUtcNow());
        await records.WriteAsync(person, signIn, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        parts.Forget();
    }

    /// <summary>A new person, to be saved. Their name is made to differ from everyone else's.</summary>
    internal async Task<PersonEntity> AddAsync(string firstName, bool adult, IReadOnlyCollection<PersonEntity> people, CancellationToken ct)
    {
        var (name, now) = (PeopleRules.NewName(firstName, people.Select(p => p.NameKey).ToHashSet()), clock.GetUtcNow());
        var person = new PersonEntity
        {
            Id = Guid.CreateVersion7(), Name = name, NameKey = PeopleRules.NameKey(name), Role = (short)(adult ? HouseholdRole.Adult : HouseholdRole.Child),
            Colour = PeopleRules.NextColour(people.Select(p => p.Colour)), CreatedAt = now, UpdatedAt = now,
        };
        await db.People.AddAsync(person, ct);
        return person;
    }

    private async Task<(SignInAnswer Answer, Guid? Person, List<PersonEntity> People, List<Guid> Over)> WhoseAsync(SignIn signIn, IQueryable<PersonEntity> from, CancellationToken ct)
    {
        var (people, today) = (await from.ToListAsync(ct), Today);
        // Somebody who has left can't be chosen, or whoever chose them would be out as well.
        var over = await db.Memberships.Where(m => m.EndsOn < today).Select(m => m.PersonId).ToListAsync(ct);
        var known = await db.SignIns.AsNoTracking().ToDictionaryAsync(s => s.PersonId, ct);
        // Someone the version before linked has no row of their own yet, and is known by subject alone.
        var (answer, person) = SignInRules.Whose(signIn, [.. people.Where(p => p.Subject is not null).Select(p => known.TryGetValue(p.Id, out var s) && s.Subject == p.Subject ? new KnownSignIn(p.Id, s.Subject, s.Issuer, s.ObjectId) : new KnownSignIn(p.Id, p.Subject!, null, null))],
            people.Any(p => SignInRules.CouldBe(p, signIn.IsAdult) && !over.Contains(p.Id)));
        return (answer, person, people, over);
    }

    /// <summary>
    /// Somebody isn't one of the household any more, by their sign-in or because their membership is over: their phones hear nothing more, and nothing of theirs is read or shown. Coming back,
    /// someone lets them in again, as when an adult comes back a child.
    /// </summary>
    internal static async Task LeftAsync(IServiceProvider services, string gone)
    {
        var db = services.GetRequiredService<HomeDbContext>();
        await db.PushDevices.Where(d => d.Enabled && db.People.Any(p => p.Id == d.PersonId && p.Subject == gone))
            .ExecuteUpdateAsync(d => d.SetProperty(x => x.Enabled, false), CancellationToken.None);
        await db.Notices.Where(n => db.People.Any(p => p.Id == n.PersonId && p.Subject == gone)).ExecuteDeleteAsync(CancellationToken.None);
        await db.PersonAccess.Where(a => db.People.Any(p => p.Id == a.PersonId && p.Subject == gone) && a.Allowed && !a.What.Contains(".")).ExecuteDeleteAsync(CancellationToken.None);
        if (await db.People.Where(p => p.Subject == gone).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(CancellationToken.None) is { } them)
        {
            foreach (var service in Connections.ConnectionStore.WithCalendars) await services.GetRequiredService<Connections.ConnectionStore>().RemoveAsync(service, them);
            await db.Calendars.Where(c => c.PersonId == them).ExecuteDeleteAsync(CancellationToken.None);
        }

        // So nothing is told them from now on (Notifier.MayOpen). Last, as it's how MembershipsOver knows that it's done.
        await db.People.Where(p => p.Subject == gone).ExecuteUpdateAsync(p => p.SetProperty(x => x.SignedInAsAdult, (bool?)null), CancellationToken.None);
    }

    /// <summary>A failure is logged and never stops anyone signing in: they'd only be missing their name and colour.</summary>
    internal static Task ClaimOnSignInAsync(TokenValidatedContext context) => ClaimAsync(context.HttpContext.RequestServices, context.Principal!, true, context.HttpContext.RequestAborted);

    /// <summary>The same when the provider has said again who they are, without their signing in.</summary>
    /// <param name="signingIn">As <see cref="FindAsync"/> has it: a session from before Foyer was registered afresh doesn't write its own subject back.</param>
    internal static async Task ClaimAsync(IServiceProvider services, System.Security.Claims.ClaimsPrincipal principal, bool signingIn, CancellationToken ct)
    {
        try
        {
            // What they are here is never part of the session, so ask for it.
            var user = await services.GetRequiredService<Auth.PlaceHere>().InHomeAsync(principal, ct);
            if (!user.IsMember())
            {
                if (PeopleRules.Read(user)?.Subject is { } gone) await LeftAsync(services, gone);
                return;
            }

            if (PeopleRules.Read(user) is not { } signIn) return;
            // Null for one who'll be asked who they are, on the page they're sent to next (WhoGate).
            if (await services.GetRequiredService<PersonDirectory>().FindAsync(signIn, signingIn, ct) is not { } person) return;
            // What their phones may be told goes by what they were let in as.
            var adult = person.SignedInAsAdult == true;
            await services.GetRequiredService<HomeDbContext>().PushDevices.Where(d => d.PersonId == person.Id && d.IsAdult != adult)
                .ExecuteUpdateAsync(d => d.SetProperty(x => x.IsAdult, adult), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<PersonDirectory>>().LogWarning(ex, "Couldn't link a sign-in to a person.");
        }
    }
}
