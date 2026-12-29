using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>
/// Accounts that are only a name: one person's everyday account that nothing was ever recorded in, such as one whose bank files aren't here. Money can go to and come
/// from it, and its balance of zero says nothing. Nothing marks one: its first transaction, opening balance or bank makes it an account like any other.
/// </summary>
public static class NamedAccounts
{
    public static Expression<Func<AccountEntity, bool>> IsOnlyAName(ProsperaDbContext db) => a =>
        a.Kind == AccountKind.Transaction && a.Source == BalanceSource.Transactions && a.ClosedOn == null && a.OpeningBalanceCents == 0 && a.Institution == "" && a.LastFour == null
            && a.Shares.Count == 1 && !db.Transactions.Any(t => t.AccountId == a.Id) && !db.RecordedValues.Any(v => v.AccountId == a.Id);

    public static Task<List<Guid>> OnlyNamesAsync(this ProsperaDbContext db, CancellationToken ct) => db.Accounts.Where(IsOnlyAName(db)).Select(a => a.Id).ToListAsync(ct);

    /// <summary>Those that the forecast can take as outside the household: not one that is a loan's offset, since what goes into it lowers the interest. Its records are as unknown as before.</summary>
    public static Task<List<Guid>> OutsideNamesAsync(this ProsperaDbContext db, DateOnly today, CancellationToken ct) => db.Accounts.Where(IsOnlyAName(db))
        .Where(a => !db.AccountOffsets.Any(o => o.OffsetId == a.Id && (o.To == null || o.To >= today))).Select(a => a.Id).ToListAsync(ct);
}
