using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Household;

/// <summary>
/// What's somebody's in Mise, when they turn out to be somebody else here: days out, votes, who a meal is for and who cooks it, and what they did in a cook. Where both are on the same meal or out for it,
/// once is enough. What only a sign-in did, such as sending a shop, is kept by the sign-in, which goes along.
/// </summary>
public static class MergedPeople
{
    /// <summary>Everything that names a person, Mise's or Foyer's.</summary>
    public static IReadOnlyList<PersonColumn> Naming(DbContext db) => [.. db.PersonColumns<PersonEntity>(), .. HomeNaming(db)];

    /// <summary>What names one of Foyer's people.</summary>
    public static IReadOnlyList<PersonColumn> HomeNaming(DbContext db) => db.PersonColumns<PersonRow>();

    /// <summary>
    /// Makes two of Mise's people one, inside the caller's transaction: what was the other's is the kept one's, with every allergy and dislike, and its sign-in and link where the kept one has none.
    /// </summary>
    public static async Task FoldAsync(MiseDbContext db, PersonEntity kept, PersonEntity other, DateTimeOffset now, CancellationToken ct)
    {
        var (subject, subjectName, home) = (other.Subject, other.SubjectName, other.HomePersonId);
        await GiveAsync(db, other.Id, kept.Id, ct);
        // Remove the other first: its sign-in, name and link are unique, and may be about to move.
        db.People.Remove(other);
        await db.SaveChangesAsync(ct);
        if (kept.Subject is null && subject is not null) (kept.Subject, kept.SubjectName) = (subject, subjectName);
        kept.HomePersonId ??= home;
        // Every allergy is kept, even past the usual 20: dropping one would be the worse failure.
        kept.Allergies = [.. PeopleRules.CleanFoods(kept.Allergies.Concat(other.Allergies))];
        kept.AllergiesSaid |= other.AllergiesSaid;
        kept.Dislikes = [.. PeopleRules.CleanFoods(kept.Dislikes.Concat(other.Dislikes))];
        kept.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    public static async Task GiveAsync(MiseDbContext db, Guid from, Guid to, CancellationToken ct)
    {
        // These have rules of their own, by what state a row is in. One question at a time is on its way, and one photo waits for the next in each cook: the kept person's.
        if (await db.CookHelpMessages.AnyAsync(m => m.PersonId == to && m.State == CookHelpMessageEntity.Asking, ct))
        {
            await db.CookHelpMessages.Where(m => m.PersonId == from && m.State == CookHelpMessageEntity.Asking).ExecuteDeleteAsync(ct);
        }

        await db.CookHelpPhotos.Where(p => p.PersonId == from && p.MessageId == null && db.CookHelpPhotos.Any(t => t.PersonId == to && t.MessageId == null && t.SessionId == p.SessionId)).ExecuteDeleteAsync(ct);
        // What both asked of Lumen on a day is what the one has asked.
        await db.CookHelpUses.Where(u => u.PersonId == to && db.CookHelpUses.Any(o => o.PersonId == from && o.Day == u.Day))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Asked, x => x.Asked + db.CookHelpUses.Where(o => o.PersonId == from && o.Day == x.Day).Select(o => o.Asked).FirstOrDefault()), ct);
        await db.GiveRowsAsync(db.PersonColumns<PersonEntity>(), from, to, ct);
    }
}
