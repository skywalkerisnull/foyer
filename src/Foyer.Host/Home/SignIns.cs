using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Linking a sign-in to a person by somebody's say-so: their own at first, or an adult's. Whoever ends up with it starts with what anyone new
/// has, less what an adult has closed to them, so nobody reaches more by becoming somebody else.
/// </summary>
internal sealed class SignIns(HomeDbContext db, HouseholdSettings settings, PersonDirectory directory, HouseholdRecords records, LettingIn letting, PartsStore parts, ModuleSet modules, ChangingPeople people, IConfiguration configuration, TimeProvider clock)
{
    /// <summary>Private to whoever signs in, so it goes where their sign-in goes and is never left for the next.</summary>
    public static readonly IReadOnlyList<Type> GoWithIt =
    [
        typeof(ConnectionEntity), typeof(CalendarEntity), typeof(PushDeviceEntity), typeof(NotificationSentEntity),
        typeof(AssistantGrantEntity), typeof(AssistantAskEntity), typeof(AssistantActEntity), typeof(LumenConversationEntity), typeof(LumenUseEntity),
        typeof(ClearedAttentionEntity), typeof(NoticeEntity), typeof(HeardBackEntity), typeof(SetupOwnStepEntity),
    ];

    /// <summary>About the person, or seen to here.</summary>
    public static readonly IReadOnlyList<Type> StayWithThePerson = [typeof(MembershipEntity), typeof(SignInEntity), typeof(PersonAccessEntity), typeof(MergeEntity), typeof(MergeRequestEntity)];

    /// <summary>What they chose for themselves. It goes with their sign-in as well, by way of <see cref="HouseholdSettings.FollowAsync"/>, so that every container hears of it.</summary>
    public static readonly IReadOnlyList<Type> GoAsSettings = [typeof(SettingValueEntity), typeof(SettingChangeEntity), typeof(NotificationChoiceEntity)];

    /// <summary>They say who they are: one of those it could be, or someone new.</summary>
    public async Task<PersonEntity> ChooseAsync(SignIn signIn, Guid? chosen, CancellationToken ct)
    {
        await using var turn = await people.BeginAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        var (answer, couldBe) = await directory.LookAsync(signIn, ct);
        if (answer != SignInAnswer.Asks) throw RpcErrors.FailedPrecondition(answer == SignInAnswer.Refused ? "This sign-in can't be linked to anyone." : "There's nothing to choose.");
        if (chosen is not null && couldBe.All(p => p.Id != chosen)) throw RpcErrors.Invalid("person_id", "They can't be chosen any more. Choose again.");
        var everyone = await db.People.ToListAsync(ct);
        var person = chosen is null ? await directory.AddAsync(signIn.FirstName, signIn.IsAdult, everyone, ct) : everyone.First(p => p.Id == chosen);
        await db.SaveChangesAsync(ct);
        if (chosen is not null)
        {
            await settings.ForgetNoticesOfAsync(db, await settings.HoldAsync(db, ct), person.Id, ct);
            await StartAfreshAsync(person.Id, ct);
            await ForgetMergesAsync(ct, person.Id);
        }

        await LinkAsync(person, signIn.Subject, signIn.IsAdult, ct);
        await records.WriteAsync(person, signIn, ct);
        await db.SaveChangesAsync(ct);
        // Someone new too, as they could have been one of those listed. Linked the moment they were added: that's how the two are told apart (SignInRules.IsNew).
        var (itself, username, isNew, added) = (Fit(signIn.FirstName, PeopleRules.NameMax), Fit(signIn.Username, 320), chosen is null, person.CreatedAt);
        await db.SignIns.Where(s => s.PersonId == person.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Unconfirmed, true).SetProperty(x => x.LinkedBy, itself).SetProperty(x => x.Username, username)
            .SetProperty(x => x.LinkedAt, x => isNew ? added : x.LinkedAt), ct);
        await transaction.CommitAsync(ct);
        parts.Forget();
        await settings.FollowedAsync();
        return person;
    }

    /// <summary>
    /// Somebody who has lost every way in gets a new account of Foyer's in their place, by an adult's invitation. Nothing private goes with it, as it may not be them: that an adult says afterwards.
    /// </summary>
    /// <param name="id">Whose place.</param>
    /// <param name="signIn">The new account.</param>
    /// <param name="me">The adult who invited them.</param>
    /// <param name="user">The same, as they are here now.</param>
    /// <param name="ct">Stops it.</param>
    internal async Task<bool> LetBackInAsync(Guid id, string from, SignIn signIn, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await people.BeginAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        db.ChangeTracker.Clear();
        var person = await db.People.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Person");
        // Done already, by another container or before it was cut short.
        if (person.Subject == signIn.Subject) return true;
        // Somebody else has the place by now.
        if (person.Subject != from) return false;
        if (id == me.Id || !await MaySayAsync(id, me, user, ct)) throw RpcErrors.Invalid("id", First);
        var version = await settings.HoldAsync(db, ct);
        await CloseAsync(person, me, "id", $"let {person.Name} back in", ct);
        await settings.ForgetNoticesOfAsync(db, version, person.Id, ct);
        await StartAfreshAsync(person.Id, ct);
        await ForgetMergesAsync(ct, person.Id);
        await LinkAsync(person, signIn.Subject, person.Role == MembershipEntity.Adult, ct);
        await records.WriteAsync(person, signIn, ct);
        await db.SaveChangesAsync(ct);
        var (itself, username) = (Fit(signIn.FirstName, PeopleRules.NameMax), Fit(signIn.Username, 320));
        await db.SignIns.Where(s => s.PersonId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Unconfirmed, true).SetProperty(x => x.LinkedBy, itself).SetProperty(x => x.Username, username), ct);
        await transaction.CommitAsync(ct);
        parts.Forget();
        await settings.FollowedAsync();
        return true;
    }

    /// <summary>An adult says it's them.</summary>
    public async Task<PersonEntity> ConfirmAsync(Guid id, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await people.BeginAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        if (!await MaySayAsync(id, me, user, ct)) throw RpcErrors.Invalid("id", id == me.Id ? "Another adult has to say it's you." : First);
        var person = await db.People.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Person");
        await db.SignIns.Where(s => s.PersonId == id && s.Unconfirmed).ExecuteUpdateAsync(s => s.SetProperty(x => x.Unconfirmed, false).SetProperty(x => x.LinkedBy, me.Name).SetProperty(x => x.Username, (string?)null), ct);
        await transaction.CommitAsync(ct);
        return person;
    }

    /// <summary>
    /// An adult says somebody is an adult or a child here. A child from now on, they're one at once: in what they may open, and in what their phones are told. Made an adult, they are as soon as their
    /// sign-in says so as well.
    /// </summary>
    /// <param name="person">Followed by this request's context. Not saved here, but the rest is, so it's called in a transaction with the turn.</param>
    internal async Task SayKindAsync(PersonEntity person, short kind, PersonEntity me, CancellationToken ct)
    {
        if (await db.Memberships.FirstOrDefaultAsync(m => m.PersonId == person.Id, ct) is not { } membership || membership.Kind == kind) return;
        if (kind != MembershipEntity.Adult)
        {
            if (await IsLastAdultAsync(person, ct)) throw RpcErrors.Invalid("role", LastAdult);
            await CloseAsync(person, me, "role", $"make {person.Name} a child", ct);
        }

        // With Foyer's own accounts no sign-in says it as well, so made an adult they are one at once too.
        var adult = kind == MembershipEntity.Adult;
        if (person.SignedInAsAdult == !adult && (!adult || Auth.FoyerAuthOptions.IsOwnProvider(configuration)))
        {
            person.SignedInAsAdult = adult;
            // As when an adult signs in as a child: someone lets them in again.
            await db.PersonAccess.Where(a => a.PersonId == person.Id && a.Allowed && !a.What.Contains(".")).ExecuteDeleteAsync(ct);
            await db.PushDevices.Where(d => d.PersonId == person.Id).ExecuteUpdateAsync(d => d.SetProperty(x => x.IsAdult, adult), ct);
        }

        (membership.Kind, membership.UpdatedAt, person.Role) = (kind, clock.GetUtcNow(), kind);
    }

    private const string LastAdult = "Somebody has to be an adult here. Another one has to sign in first.";

    /// <summary>
    /// Whether the home would have no adult without them. For one who's confirmed it takes another who is, or what's left would be somebody with only their own word for who they are.
    /// </summary>
    internal async Task<bool> IsLastAdultAsync(PersonEntity person, CancellationToken ct)
    {
        if (person.Subject is null || person.SignedInAsAdult != true) return false;
        // One whose membership is to end doesn't count.
        var adults = await db.People.Where(p => p.Subject != null && p.SignedInAsAdult == true && !db.Memberships.Any(m => m.PersonId == p.Id && m.EndsOn != null))
            .Select(p => new { p.Id, Unconfirmed = db.SignIns.Any(s => s.PersonId == p.Id && s.Unconfirmed) }).ToListAsync(ct);
        var confirmed = !await db.SignIns.AnyAsync(s => s.PersonId == person.Id && s.Unconfirmed, ct);
        return !adults.Any(a => a.Id != person.Id && (!confirmed || !a.Unconfirmed));
    }

    /// <summary>
    /// An adult gives someone's sign-in to somebody who has none, or to a new person of its own. What's private goes with it; what each of them could do beyond
    /// what anyone new can, doesn't. What's closed to the first is closed to the second as well. Their own, to somebody here, waits for another adult to confirm.
    /// </summary>
    /// <returns>Who has it now, and whether the first was only there for it: added as someone new, and confirmed by nobody.</returns>
    internal async Task<(PersonEntity To, bool WasNew)> MoveInTurnAsync(Guid fromId, Guid? toId, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        var before = await db.SignIns.AsNoTracking().Where(s => s.PersonId == fromId && s.Unconfirmed).Join(db.People, s => s.PersonId, p => p.Id, (s, p) => new { p.CreatedAt, s.LinkedAt }).FirstOrDefaultAsync(ct);
        var to = await MoveHereAsync(fromId, toId, me, user, ct);
        await ForgetMergesAsync(ct, fromId, to.Id);
        return (to, before is not null && SignInRules.IsNew(before.CreatedAt, before.LinkedAt));
    }

    /// <summary>What was asked about someone was asked while they were somebody else.</summary>
    private Task ForgetMergesAsync(CancellationToken ct, params Guid[] about) => db.MergeRequests.Where(m => about.Contains(m.KeepId) || about.Contains(m.OtherId)).ExecuteDeleteAsync(ct);

    /// <summary>The same, for one who has the turn (<see cref="ChangingPeople"/>).</summary>
    /// <param name="same">The two are being made one, so what the second chose is their own and holds.</param>
    /// <param name="also">Saved with it or not at all: nothing here can refuse any more when it's called.</param>
    internal async Task<PersonEntity> MoveHereAsync(Guid fromId, Guid? toId, PersonEntity me, ClaimsPrincipal user, CancellationToken ct, bool same = false, Func<Task>? also = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        if (!await IsStillAsync(me, user, ct)) throw RpcErrors.Invalid("id", First);
        var mine = await db.SignIns.AsNoTracking().FirstOrDefaultAsync(s => s.PersonId == me.Id && s.Unconfirmed, ct);
        if (!SignInRules.MayGiveUp(fromId == me.Id, toId is not null, user.IsAdult(), mine is not null, mine is not null && SignInRules.IsNew(me.CreatedAt, mine.LinkedAt)))
        {
            if (!user.IsAdult()) throw RpcErrors.PermissionDenied("Only adults can move a sign-in.");
            if (!await MaySayAsync(null, me, user, ct)) throw RpcErrors.Invalid("id", First);
        }

        // Read again: who's asking may be the one it's taken from.
        db.ChangeTracker.Clear();
        var everyone = await db.People.ToListAsync(ct);
        var from = everyone.FirstOrDefault(p => p.Id == fromId) ?? throw RpcErrors.NotFound("Person");
        if (from.Subject is not { } subject) throw RpcErrors.Invalid("id", $"{from.Name} has no sign-in.");
        var kept = await db.SignIns.AsNoTracking().FirstOrDefaultAsync(s => s.PersonId == fromId, ct);
        var adult = from.SignedInAsAdult ?? from.Role == MembershipEntity.Adult;
        var called = kept is { Unconfirmed: true, LinkedBy: { Length: > 0 } itself } ? itself : from.Name;
        // Giving up a place nobody confirmed, they're new by their own word: they could still be somebody else here.
        var givesUp = fromId == me.Id && toId is null && kept is { Unconfirmed: true };
        var waits = givesUp || SignInRules.WaitsForAnother(fromId == me.Id, toId is not null, letting.MayEnter(user));
        var to = toId is null ? await directory.AddAsync(called, adult, everyone, ct)
            : everyone.FirstOrDefault(p => p.Id == toId) ?? throw RpcErrors.Invalid("to_id", "Choose somebody in the household.");
        if (to.Subject is not null) throw RpcErrors.Invalid("to_id", $"{to.Name} signs in already.");
        if (to.NeverSignsIn) throw RpcErrors.Invalid("to_id", $"It says {to.Name} won't be signing in. Change that first.");
        // They're a child there, whatever their sign-in says.
        if (adult && to.Role != MembershipEntity.Adult && await IsLastAdultAsync(from, ct)) throw RpcErrors.Invalid("to_id", LastAdult);
        var version = await settings.HoldAsync(db, ct);
        await CloseAsync(from, me, "id", $"move {from.Name}'s sign-in", ct);
        await db.SaveChangesAsync(ct);
        await StartAfreshAsync(to.Id, ct);
        if (!same) await settings.ForgetNoticesOfAsync(db, version, to.Id, ct);
        await settings.FollowAsync(db, version, fromId, to.Id, same: false, me.Id, ct);
        await db.PersonAccess.Where(a => a.PersonId == fromId && a.Allowed).ExecuteDeleteAsync(ct);
        await CloseToAsync(db, fromId, to.Id, ct);
        await db.GiveRowsAsync(Private(), fromId, to.Id, ct);
        to.DeviceZone = from.DeviceZone;
        (from.Subject, from.SignedInAsAdult, from.DeviceZone, from.UpdatedAt) = (null, null, null, clock.GetUtcNow());
        await db.SignIns.Where(s => s.PersonId == fromId).ExecuteDeleteAsync(ct);
        // Before the other has it: no two may have the same.
        await db.SaveChangesAsync(ct);
        await LinkAsync(to, subject, adult && to.Role == MembershipEntity.Adult, ct);
        db.SignIns.Add(new SignInEntity { Id = Guid.CreateVersion7(), PersonId = to.Id, Subject = subject, Issuer = kept?.Issuer, ObjectId = kept?.ObjectId, LinkedAt = givesUp ? to.CreatedAt : clock.GetUtcNow(), Unconfirmed = waits, LinkedBy = waits ? called : me.Name, Username = waits ? Fit(PeopleRules.Read(user)?.Username, 320) : null });
        await db.SaveChangesAsync(ct);
        foreach (var person in new[] { from, to }) await records.WriteAsync(person, null, ct);
        await db.SaveChangesAsync(ct);
        if (also is not null) await also();
        await transaction.CommitAsync(ct);
        parts.Forget();
        await settings.FollowedAsync();
        return to;
    }

    /// <summary>What's closed to one is closed to the other as well.</summary>
    internal static async Task CloseToAsync(HomeDbContext db, Guid from, Guid to, CancellationToken ct)
    {
        var closed = await db.PersonAccess.AsNoTracking().Where(a => a.PersonId == from && !a.Allowed).ToListAsync(ct);
        await db.UpsertAllAsync(closed.Select(a => new PersonAccessEntity { PersonId = to, What = a.What, Allowed = false, UpdatedAt = a.UpdatedAt }), ct, change: a => a.Allowed);
    }

    private const string First = "Another adult has to say who you are first.";

    /// <summary>
    /// Refuses whoever may not say who's who, or what others may do, for themselves: an adult nobody has confirmed, and an assistant. <see cref="Policies.Adult"/> has asked already, but before their
    /// turn came: ask this again once nobody else can change it.
    /// </summary>
    public async Task MustSayAsync(PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.IsAdult() || user.IsAssistant() || !await MaySayAsync(null, me, user, ct)) throw RpcErrors.Invalid("id", First);
    }

    /// <summary>Whether they still are who they were as they asked: their sign-in may have been moved while they waited.</summary>
    internal Task<bool> IsStillAsync(PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        var subject = PeopleRules.Read(user)?.Subject;
        return db.People.AnyAsync(p => p.Id == me.Id && p.Subject != null && p.Subject == subject, ct);
    }

    /// <summary>Whether they may say whose somebody's sign-in is (<see cref="SignInRules.MaySay"/>). Never by a place their sign-in has left, nor by having been an adult as they asked.</summary>
    /// <param name="whose">Null for another's than their own.</param>
    public async Task<bool> MaySayAsync(Guid? whose, PersonEntity me, ClaimsPrincipal user, CancellationToken ct) =>
        await IsStillAsync(me, user, ct) && await db.Memberships.AnyAsync(m => m.PersonId == me.Id && m.Kind == MembershipEntity.Adult, ct) && SignInRules.MaySay(whose == me.Id, await db.SignIns.AnyAsync(s => s.PersonId == me.Id && s.Unconfirmed, ct), letting.MayEnter(user),
            await db.People.AnyAsync(p => p.Id != me.Id && p.Subject != null && p.SignedInAsAdult == true && !db.SignIns.Any(s => s.PersonId == p.Id && s.Unconfirmed), ct));

    /// <summary>Why this adult can't let that person back in as things are, or null: what <see cref="LetBackInAsync"/> would refuse, for whoever asks before anything is used up by it.</summary>
    internal async Task<string?> WhyNotBackInAsync(PersonEntity person, PersonEntity me, CancellationToken ct)
    {
        foreach (var part in await db.Parts.AsNoTracking().Where(p => p.LetInOnly).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(ct))
        {
            if (await WhyNotCloseAsync(part, person, me, $"let {person.Name} back in", ct) is { } why) return why;
        }

        return null;
    }

    private Task<bool> IsInAsync(string part, PersonEntity person, CancellationToken ct) => db.PersonAccess.AnyAsync(a => a.PersonId == person.Id && a.What == part && a.Allowed, ct);

    private async Task<string?> WhyNotCloseAsync(string part, PersonEntity person, PersonEntity me, string does, CancellationToken ct)
    {
        if (!await IsInAsync(part, person, ct)) return null;
        var (name, adults) = (modules.Known.FirstOrDefault(m => m.Id == part)?.Name ?? part, await letting.AdultsInAsync(part, ct));
        return !adults.Contains(me.Id) ? $"Only an adult who's in {name} can {does}."
            : adults is [var last] && last == person.Id ? $"Someone has to stay in {name}. Let another adult in first." : null;
    }

    /// <summary>Puts them out of every part that opens only to those let in, by the same rules as doing it part by part.</summary>
    private async Task CloseAsync(PersonEntity person, PersonEntity me, string field, string does, CancellationToken ct)
    {
        foreach (var part in (await db.Parts.AsNoTracking().Where(p => p.LetInOnly).OrderBy(p => p.Id).ForUpdate().ToListAsync(ct)).Select(p => p.Id))
        {
            if (!await IsInAsync(part, person, ct)) continue;
            if (await WhyNotCloseAsync(part, person, me, does, ct) is { } why) throw RpcErrors.Invalid(field, why);
            await letting.NoteAsync(part, person.Name, me.Name, false, clock.GetUtcNow(), ct);
        }
    }

    private async Task LinkAsync(PersonEntity person, string subject, bool adult, CancellationToken ct)
    {
        (person.Subject, person.SignedInAsAdult, person.UpdatedAt) = (subject, adult, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Someone without a sign-in should have neither a yes nor anything private. This makes sure of it as they get one.</summary>
    private async Task StartAfreshAsync(Guid person, CancellationToken ct)
    {
        await db.PersonAccess.Where(a => a.PersonId == person && a.Allowed).ExecuteDeleteAsync(ct);
        await db.SignIns.Where(s => s.PersonId == person).ExecuteDeleteAsync(ct);
        await db.DeleteRowsAsync(Private(), person, ct);
    }

    private IEnumerable<PersonColumn> Private() => db.PersonColumns<PersonEntity>().Where(c => GoWithIt.Contains(c.Type.ClrType));

    /// <summary>
    /// Every other column that names somebody, for two being made one: who planned the move, whose job it is, who chose where home is. What's private went with their sign-in, what they chose is the
    /// settings' to move, and the rest of <see cref="StayWithThePerson"/> is each person's own.
    /// </summary>
    internal static IReadOnlyList<PersonColumn> SaysWho(DbContext db) =>
        [.. db.PersonColumns<PersonEntity>().Where(c => !GoWithIt.Contains(c.Type.ClrType) && !StayWithThePerson.Contains(c.Type.ClrType) && !GoAsSettings.Contains(c.Type.ClrType) && !HouseholdSettings.ChangedBy.Contains(c.Type.ClrType))];

    private static string? Fit(string? said, int most) => said?.Length > most ? said[..most] : said;
}
