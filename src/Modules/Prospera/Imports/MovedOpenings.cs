using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Imports;

/// <summary>
/// What a person says a balance is always wins, also over what an import goes back to when it is removed. So a correction is written down on the imports that moved the opening, when it is made:
/// only then does the account hold exactly what the person was looking at.
/// </summary>
internal static class MovedOpenings
{
    /// <summary>Keeps the account's imports as they are until the transaction ends. Before the account is locked, as removing one does.</summary>
    public static Task LockAsync(ProsperaDbContext db, Guid accountId, CancellationToken ct) =>
        db.Imports.Where(i => i.AccountId == accountId && i.State == ImportState.Confirmed).OrderBy(i => i.Id).ForNoKeyUpdate().Select(i => i.Id).ToListAsync(ct);

    /// <summary>
    /// The opening's balance was <paramref name="was"/>, and is now what the account has. Goes back from there, one import that moved it at a time: each now goes back to its earlier date with the
    /// balance that the account has then, with every transaction that is there. One that the opening no longer rests on is passed by, such as when a person changed the date.
    /// </summary>
    public static async Task CorrectedAsync(ProsperaDbContext db, AccountEntity account, long was, CancellationToken ct)
    {
        var left = await db.Imports.Where(i => i.AccountId == account.Id && i.State == ImportState.Confirmed && i.NewOpeningDate != null && i.PreviousOpeningDate != null)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).ToListAsync(ct);
        var written = (Date: (DateOnly?)account.OpeningDate, Cents: (long?)was);
        var now = written with { Cents = account.OpeningBalanceCents };
        while (left.Find(i => (i.NewOpeningDate, i.NewOpeningBalanceCents) == written) is { } import)
        {
            left.Remove(import);
            written = (import.PreviousOpeningDate, import.PreviousOpeningBalanceCents);
            (import.NewOpeningDate, import.NewOpeningBalanceCents) = now;
            var to = written.Date;
            now = (to, account.OpeningBalanceCents + await db.Transactions.Where(t => t.AccountId == account.Id && t.Date < to).SumAsync(t => t.AmountCents, ct));
            (import.PreviousOpeningDate, import.PreviousOpeningBalanceCents) = now;
        }
    }
}
