using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;

namespace Prospera.Server.Reconciliations;

/// <summary>A finished reconciliation beside what its transactions, and those before, come to now.</summary>
/// <param name="ClosingCents">The statement's balance, as recorded on the account.</param>
/// <param name="ReconciledCents">The opening balance with every transaction on it and on those before.</param>
internal sealed record Statement(Guid Id, Guid AccountId, DateOnly Date, long ClosingCents, long ReconciledCents, int Count, uint Version)
{
    /// <summary>Zero while it still agrees.</summary>
    public long DifferenceCents => ClosingCents - ReconciledCents;
}

/// <summary>Reads what has been reconciled.</summary>
internal static class Statements
{
    /// <summary>
    /// Every finished statement of these accounts, in date order. One disagrees once a transaction on it, or on one before, is
    /// deleted or its amount changed, or is given a date after its statement's, or the opening balance changes.
    /// </summary>
    public static async Task<ILookup<Guid, Statement>> StatementsAsync(this ProsperaDbContext db, IReadOnlyCollection<Guid> accountIds, CancellationToken ct)
    {
        var finished = await (from r in db.Reconciliations.AsNoTracking()
                              where r.IsFinished && accountIds.Contains(r.AccountId)
                              join v in db.RecordedValues on new { r.AccountId, Date = r.StatementDate } equals new { v.AccountId, v.Date } into values
                              from v in values.DefaultIfEmpty()
                              join a in db.Accounts on r.AccountId equals a.Id
                              orderby r.StatementDate
                              select new
                              {
                                  r.Id, r.AccountId, r.StatementDate, r.Version, a.OpeningBalanceCents,
                                  Closing = v == null ? r.ClosingCents : v.AmountCents,
                                  Count = db.ReconciliationTicks.Count(k => k.ReconciliationId == r.Id && db.Transactions.Any(t => t.Id == k.TransactionId && t.Date <= r.StatementDate)),
                                  Sum = (from k in db.ReconciliationTicks
                                         join t in db.Transactions on k.TransactionId equals t.Id
                                         where k.ReconciliationId == r.Id && t.Date <= r.StatementDate
                                         select (long?)t.AmountCents).Sum() ?? 0,
                              }).ToListAsync(ct);
        return finished.GroupBy(r => r.AccountId).SelectMany(account =>
        {
            var balance = account.First().OpeningBalanceCents;
            return account.Select(r => new Statement(r.Id, r.AccountId, r.StatementDate, r.Closing, balance += r.Sum, r.Count, r.Version)).ToList();
        }).ToLookup(s => s.AccountId);
    }

    /// <summary>
    /// The transactions that are on no finished statement. One given a date after its statement's is off it, so a later
    /// statement can have it.
    /// </summary>
    public static IQueryable<TransactionEntity> Unreconciled(this ProsperaDbContext db) =>
        db.Transactions.Where(t => !db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished && t.Date <= r.StatementDate)));

    /// <summary>The statement date of each of these that is reconciled, by transaction id.</summary>
    /// <remarks>The ticks first, and then those transactions' dates: just after a large import PostgreSQL takes a home to have next to no transactions, and would look for each of them among all the ids.</remarks>
    public static async Task<IReadOnlyDictionary<Guid, DateOnly>> ReconciledOnAsync(this ProsperaDbContext db, IReadOnlyCollection<Guid> transactionIds, CancellationToken ct)
    {
        var ticks = await (from k in db.ReconciliationTicks
                           join r in db.Reconciliations on k.ReconciliationId equals r.Id
                           where r.IsFinished && transactionIds.Contains(k.TransactionId)
                           select new { k.TransactionId, r.StatementDate }).ToListAsync(ct);
        if (ticks.Count == 0) return new Dictionary<Guid, DateOnly>();
        var ticked = ticks.Select(k => k.TransactionId).ToList();
        var dates = await db.Transactions.Where(t => ticked.Contains(t.Id)).Select(t => new { t.Id, t.Date }).ToDictionaryAsync(t => t.Id, t => t.Date, ct);
        return ticks.Where(k => dates.TryGetValue(k.TransactionId, out var date) && date <= k.StatementDate).ToDictionary(k => k.TransactionId, k => k.StatementDate);
    }
}
