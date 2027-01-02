using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>
/// Removing people, making two who are the same person one, and saying who a part's own people are. Each holds the turn throughout (<see cref="ChangingPeople"/>), and
/// the parts are asked again just before anyone goes, with the person held so that nothing new can point at them.
/// </summary>
internal sealed partial class Merging(HomeDbContext db, HouseholdSettings settings, SignIns signIns, LettingIn letting, PartsAboutPeople about, PartsStore parts, ChangingPeople changing, TimeProvider clock, ILogger<Merging> log)
{
    /// <summary>Every part is asked first, and any that has something of theirs, or can't say, stops it.</summary>
    public async Task RemoveAsync(Guid id, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await changing.BeginAsync(ct);
        await signIns.MustSayAsync(me, user, ct);
        await RemoveHereAsync(id, me, turn, ct);
    }

    /// <summary>
    /// Gives someone's sign-in to somebody else (<see cref="SignIns.MoveInTurnAsync"/>). One who was only added for it, and turns out to be somebody here, goes when nothing is theirs:
    /// otherwise there'd be an empty second one of them, for whoever signs in next to choose.
    /// </summary>
    public async Task<PersonEntity> MoveSignInAsync(Guid fromId, Guid? toId, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await changing.BeginAsync(ct);
        var (to, wasNew) = await signIns.MoveInTurnAsync(fromId, toId, me, user, turn, ct);
        if (!wasNew || toId is null) return to;
        db.ChangeTracker.Clear();
        try
        {
            if (!await db.People.AnyAsync(p => p.Id == fromId && p.BirthYear != null, CancellationToken.None)) await RemoveHereAsync(fromId, me, turn, CancellationToken.None);
        }
        catch (Grpc.Core.RpcException)
        {
            // Something is theirs, or a part can't say. The sign-in has moved all the same, and an adult can remove them.
        }
        catch (Exception ex)
        {
            // The same: it has moved, so whoever asked isn't told that it failed.
            NotRemoved(ex);
        }

        return to;
    }

    private async Task RemoveHereAsync(Guid id, PersonEntity me, ChangingTurn turn, CancellationToken ct)
    {
        var person = await FindAsync(id, ct);
        if (id == me.Id) throw RpcErrors.Invalid("id", "You can't remove yourself.");
        if (MergeRules.StopsRemoving(person.Name, await about.HoldsAsync(id, ct)) is { } why) throw RpcErrors.Invalid("id", why);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await HoldStillAsync(id, ct);
        if (MergeRules.StopsRemoving(person.Name, await about.StillHoldsAsync(id, ct)) is { } since) throw RpcErrors.Invalid("id", since);
        if (await letting.RemovalStoppedByAsync(id, me.Subject, ct) is { } part) throw RpcErrors.Invalid("id", $"Only an adult who's in {part} can remove {person.Name}.");
        await GoAsync(id, person.Name, ct);
        await turn.StillMineAsync(db, ct);
        await transaction.CommitAsync(ct);
        parts.Forget();
    }

    /// <summary>
    /// Makes two people one: the first is kept, with whatever was the other's. When whoever asks is one of the two nothing changes yet: another adult is asked,
    /// about both (<see cref="SignInRules.WaitsForAnother"/>).
    /// </summary>
    /// <returns>The person kept, or null when it waits for another adult.</returns>
    public async Task<PersonEntity?> MergeAsync(Guid keepId, Guid otherId, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await changing.BeginAsync(ct);
        await signIns.MustSayAsync(me, user, ct);
        if (await Unfinished().AnyAsync(m => m.PersonId == keepId && m.OtherId == otherId, ct) || !SignInRules.WaitsForAnother(me.Id == keepId || me.Id == otherId, true, letting.MayEnter(user))) return await MergeHereAsync(keepId, otherId, me, user, turn, ct);
        await CheckAsync(keepId, otherId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.MergeRequests.Where(m => m.AskedBy == me.Id).ExecuteDeleteAsync(ct);
        db.MergeRequests.Add(new() { Id = Guid.CreateVersion7(), KeepId = keepId, OtherId = otherId, AskedBy = me.Id, AskedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await turn.StillMineAsync(db, ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    /// <summary>Another adult says they are the same. It's done as if they'd asked for it themselves.</summary>
    public async Task<PersonEntity> ApproveAsync(Guid id, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await changing.BeginAsync(ct);
        await signIns.MustSayAsync(me, user, ct);
        // Begun and failed half way: it was agreed to then.
        if (await Unfinished().FirstOrDefaultAsync(m => m.Id == id, ct) is { } begun) return await MergeHereAsync(begun.PersonId, begun.OtherId, me, user, turn, ct);
        // Pressed twice, or by two of them: it's done. A question that was agreed to gave the note its id.
        if (await db.Merges.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct) is { } done) return await FindAsync(done.PersonId, ct);
        var asked = await db.MergeRequests.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw RpcErrors.NotFound("Merge");
        if (!MergeRules.MayAnswer(asked, me.Id)) throw RpcErrors.Invalid("id", "Another adult has to say so.");
        return await MergeHereAsync(asked.KeepId, asked.OtherId, me, user, turn, ct, asked.Id);
    }

    /// <summary>Another adult says they aren't, or whoever asked takes it back. Nothing had changed.</summary>
    public async Task DropAsync(Guid id, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var turn = await changing.BeginAsync(ct);
        var mine = await db.MergeRequests.AnyAsync(m => m.Id == id && m.AskedBy == me.Id, ct) && await signIns.IsStillAsync(me, user, ct);
        if (!mine) await signIns.MustSayAsync(me, user, ct);
        await db.MergeRequests.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
    }

    /// <summary>What was begun and failed half way, the first note of each. Both are still here, and some of the second's is the first's already.</summary>
    public async Task<IReadOnlyList<MergeEntity>> UnfinishedAsync(CancellationToken ct)
    {
        var begun = await Unfinished().Select(m => m.Id).ToListAsync(ct);
        // One still running isn't half way for want of anybody. Once nobody has the turn, those begun before then and still not done are.
        if (begun.Count == 0 || await changing.IsTakenAsync(ct)) return [];
        return [.. (await Unfinished().Where(m => begun.Contains(m.Id)).OrderBy(m => m.At).ToListAsync(ct)).DistinctBy(m => (m.PersonId, m.OtherId))];
    }

    // The note is saved as the first thing moves, and the second person goes with the last.
    private IQueryable<MergeEntity> Unfinished() => db.Merges.AsNoTracking().Where(m => db.People.Any(p => p.Id == m.OtherId));

    /// <summary>What's waiting for an adult, with whether there's one who could say, besides whoever asked.</summary>
    public async Task<IReadOnlyList<(MergeRequestEntity Asked, bool SomebodyCan)>> WaitingAsync(CancellationToken ct)
    {
        // One that's begun isn't a question any more.
        var begun = Unfinished();
        var asked = await db.MergeRequests.AsNoTracking().Where(m => !begun.Any(u => u.PersonId == m.KeepId && u.OtherId == m.OtherId)).OrderBy(m => m.AskedAt).ToListAsync(ct);
        if (asked.Count == 0) return [];
        var adults = await db.People.Where(p => p.Subject != null && p.SignedInAsAdult == true && !db.SignIns.Any(s => s.PersonId == p.Id && s.Unconfirmed)).Select(p => p.Id).ToListAsync(ct);
        return [.. asked.Select(m => (m, adults.Exists(a => MergeRules.MayAnswer(m, a))))];
    }

    /// <summary>If a part fails half way both are still here, and the adults are shown it to finish (<see cref="UnfinishedAsync"/>).</summary>
    private async Task<PersonEntity> MergeHereAsync(Guid keepId, Guid otherId, PersonEntity me, ClaimsPrincipal user, ChangingTurn turn, CancellationToken ct, Guid? asked = null)
    {
        var (keep, other) = await CheckAsync(keepId, otherId, ct);
        var closed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, part) in await parts.AllAsync(ct))
        {
            if (!LettingIn.MayChange(part, part.LetInOnly ? await letting.AdultsInAsync(id, ct) : [], me.Id)) closed.Add(id);
        }

        var (holds, mayMove) = (await about.HoldsAsync(otherId, ct), await about.MayMoveAsync(otherId, keepId, ct));
        if (MergeRules.StopsMerging(keep.Name, other.Name, holds, mayMove, closed) is { } why) throw RpcErrors.Invalid("other_id", why);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await letting.RemovalStoppedByAsync(otherId, me.Subject, ct) is { } part) throw RpcErrors.Invalid("other_id", $"Only an adult who's in {part} can do that.");
        }

        // Noted as the first thing moves and not before, as until then it can still be refused. From there it's seen through, though whoever asked has gone: a phone
        // that lost its connection mustn't leave them half one.
        if (other.Subject is not null) await signIns.MoveHereAsync(otherId, keepId, me, user, turn, ct, same: true, () => NoteAsync(asked, keepId, other, me, user, ct));
        else await NoteAsync(asked, keepId, other, me, user, ct);
        ct = CancellationToken.None;
        foreach (var part in about.Installed)
        {
            if ((await about.MoveAsync(part, otherId, keepId, ct)).Answer is not { Is: true })
            {
                throw RpcErrors.Invalid("other_id", $"{part.Name} didn't answer half way through. Nothing is lost, and both are still here: do it again to finish.");
            }
        }

        db.ChangeTracker.Clear();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var version = await settings.HoldAsync(db, ct);
            await HoldStillAsync(otherId, ct);
            if (MergeRules.StopsFinishing(other.Name, await about.StillPointsAtAsync(otherId, ct)) is { } since) throw RpcErrors.Invalid("other_id", since);
            (keep, other) = (await FindAsync(keepId, ct), await FindAsync(otherId, ct));
            await SignIns.CloseToAsync(db, otherId, keepId, ct);
            await settings.FollowAsync(db, version, otherId, keepId, same: true, me.Id, ct);
            await db.GiveRowsAsync(SignIns.SaysWho(db), otherId, keepId, ct);
            (keep.BirthYear, keep.UpdatedAt) = (keep.BirthYear ?? other.BirthYear, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            // Whoever became the second is part of the first now.
            await db.Merges.Where(m => m.PersonId == otherId && m.OtherId != keepId).ExecuteUpdateAsync(m => m.SetProperty(x => x.PersonId, keepId), ct);
            await GoAsync(otherId, other.Name, ct);
            await turn.StillMineAsync(db, ct);
            await transaction.CommitAsync(ct);
        }

        parts.Forget();
        await settings.FollowedAsync();
        return keep;
    }

    /// <summary>Once for each who did it: finishing what failed half way isn't another, and doesn't hide who began.</summary>
    private async Task NoteAsync(Guid? asked, Guid keepId, PersonEntity other, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        var by = PeopleRules.Read(user)!;
        if (await db.Merges.AnyAsync(m => m.PersonId == keepId && m.OtherId == other.Id && m.BySubject == by.Subject, ct)) return;
        db.Merges.Add(new() { Id = asked ?? Guid.CreateVersion7(), PersonId = keepId, OtherId = other.Id, OtherName = other.Name, ByName = me.Name, BySubject = by.Subject, ByIssuer = by.Issuer, ByObjectId = by.ObjectId, At = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The two, if they may be made one as far as Foyer itself goes.</summary>
    private async Task<(PersonEntity Keep, PersonEntity Other)> CheckAsync(Guid keepId, Guid otherId, CancellationToken ct)
    {
        if (keepId == otherId) throw RpcErrors.Invalid("other_id", "Choose two different people.");
        var (keep, other) = (await FindAsync(keepId, ct), await FindAsync(otherId, ct));
        if (keep.Subject is not null && other.Subject is not null) throw RpcErrors.Invalid("other_id", $"{keep.Name} and {other.Name} both sign in. Take the sign-in away from one of them first.");
        var unconfirmed = await db.SignIns.Where(s => s.Unconfirmed && (s.PersonId == keepId || s.PersonId == otherId)).Select(s => (Guid?)s.PersonId).FirstOrDefaultAsync(ct);
        if (unconfirmed is { } one) throw RpcErrors.Invalid("other_id", $"Nobody has confirmed yet that it's {(one == keepId ? keep : other).Name} who signs in. An adult has to do that first.");
        return (keep, other);
    }

    /// <summary>
    /// Until the transaction ends, nothing new can point at them, in any part: a foreign key waits for this row. What was being written has been by now, so
    /// what the parts say next is the last word.
    /// </summary>
    private async Task HoldStillAsync(Guid person, CancellationToken ct)
    {
        if (await db.People.AsNoTracking().Where(p => p.Id == person).ForUpdate().FirstOrDefaultAsync(ct) is null) throw RpcErrors.NotFound("Person");
    }

    private async Task GoAsync(Guid person, string name, CancellationToken ct)
    {
        try
        {
            await db.People.Where(p => p.Id == person).ExecuteDeleteAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
        {
            // A part that has something and said it hadn't: the database has the last word.
            throw RpcErrors.Invalid("id", $"Something here is still {name}'s, so they can't be removed.");
        }
    }

    private async Task<PersonEntity> FindAsync(Guid id, CancellationToken ct) => await db.People.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Person");

    /// <summary>
    /// The people parts have of their own whom nobody has said is anyone here, from the parts this adult can open: a closed one's names are private. Null for
    /// one that didn't answer.
    /// </summary>
    public async Task<IReadOnlyList<PartSaid<List<PartPerson>>>> ToLinkAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var open = new List<ModuleInfo>();
        foreach (var part in about.Installed) if (await parts.StateAsync(part.Id, user, ct: ct) != PartState.Hidden) open.Add(part);
        return await Task.WhenAll(open.Select(p => about.UnlinkedAsync(p, ct)));
    }

    public async Task LinkAsync(string part, string id, Guid person, PersonEntity me, ClaimsPrincipal user, CancellationToken ct)
    {
        if (about.Installed.FirstOrDefault(m => m.Id == part) is not { } info || await parts.StateAsync(part, user, ct: ct) == PartState.Hidden) throw RpcErrors.NotFound("Part");
        await using var turn = await changing.BeginAsync(ct);
        await signIns.MustSayAsync(me, user, ct);
        var name = (await FindAsync(person, ct)).Name;
        var said = await about.LinkAsync(info, id, person, ct);
        if (said.Answer is null) throw RpcErrors.Invalid("person_id", $"{info.Name} didn't answer. Try again in a moment.");
        if (!said.Answer.Is) throw RpcErrors.Invalid("person_id", $"{info.Name} couldn't do that. {name} may be somebody else there already.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in was moved, but whoever had been added for it couldn't be removed")]
    private partial void NotRemoved(Exception ex);
}
