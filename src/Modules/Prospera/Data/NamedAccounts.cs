using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;

namespace Prospera.Server.Data;

/// <summary>
/// Accounts that are only a name: one person's everyday account that nothing was ever recorded in, such as one whose bank files aren't here. Money can go to and come
/// from it, and its balance of zero says nothing. Nothing marks one: its first transaction, opening balance or bank makes it an account like any other. So does being
/// a loan's offset, since what goes into it then lowers the interest.
/// </summary>
public static class NamedAccounts
{
    /// <summary>Whether nothing was recorded in one, a loan's offset or not.</summary>
    public static Expression<Func<AccountEntity, bool>> HasNoRecords(ProsperaDbContext db) => a =>
        a.Kind == AccountKind.Transaction && a.Source == BalanceSource.Transactions && a.ClosedOn == null && a.OpeningBalanceCents == 0 && a.Institution == "" && a.LastFour == null
            && a.Shares.Count == 1 && !db.Transactions.Any(t => t.AccountId == a.Id) && !db.RecordedValues.Any(v => v.AccountId == a.Id);

    public static IQueryable<AccountEntity> OnlyNames(this ProsperaDbContext db, DateOnly today) =>
        db.Accounts.Where(HasNoRecords(db)).Where(a => !db.AccountOffsets.Any(o => o.OffsetId == a.Id && (o.To == null || o.To >= today)));

    public static Task<List<Guid>> OnlyNamesAsync(this ProsperaDbContext db, DateOnly today, CancellationToken ct) => db.OnlyNames(today).Select(a => a.Id).ToListAsync(ct);
}
