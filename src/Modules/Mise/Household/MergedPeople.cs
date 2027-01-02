using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Household;

/// <summary>
/// What's somebody's in Mise, when they turn out to be somebody else here: days out, votes, who a meal is for and who cooks it, and what they did in a cook. Where both are on the same meal or out for it,
/// once is enough. What only a sign-in did, such as sending a shop, is kept by the sign-in, which goes along.
/// </summary>
public static class MergedPeople
{
    public static IReadOnlyList<PersonColumn> Naming(DbContext db) => db.PersonColumns<PersonEntity>();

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
        await db.GiveRowsAsync(Naming(db), from, to, ct);
    }
}
