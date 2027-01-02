using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>
/// Transfers whose other side should have been here by now. They count as transfers, so a purchase marked by mistake would
/// be nobody's spending without a word: these are what the pages warn of.
/// </summary>
internal static class MissingSides
{
    /// <summary>
    /// The transactions that wait for an account with transactions of its own, once that account has records from after the few days a transfer takes, is
    /// closed, or as long has gone by as one waits. One from before the account's opening date waits for nothing: its other side is in the opening balance.
    /// Neither does one from before the records of an account that began as only a name, whose opening says nothing.
    /// </summary>
    public static Task<List<TransactionEntity>> FindAsync(ProsperaDbContext db, DateOnly today, TransferRules rules, CancellationToken ct)
    {
        var late = today.AddDays(-rules.WaitingDays);
        var apart = rules.DaysApart;
        // One that is only a name has no records to be late with.
        var names = db.Accounts.Where(NamedAccounts.IsOnlyAName(db)).Select(a => a.Id);
        return (from t in db.Transactions.AsNoTracking()
                join a in db.Accounts on t.TransferAccountId equals a.Id
                where a.Source == BalanceSource.Transactions && t.Date >= a.OpeningDate && !names.Contains(a.Id)
                    // It began on the day of the oldest transaction there was then, on whichever account.
                    && !(a.OpeningBalanceCents == 0 && db.Transactions.Any(m => m.AccountId != a.Id && m.Date == a.OpeningDate)
                        && db.Transactions.Any(o => o.AccountId == a.Id) && !db.Transactions.Any(o => o.AccountId == a.Id && o.Date <= t.Date))
                    && (t.Date < late || a.ClosedOn != null 
                        // Its newest, which the index has at hand. "Any later than that" would work a day out for each of its payments.
                        || db.Transactions.Where(o => o.AccountId == a.Id).Max(o => (DateOnly?)o.Date) > t.Date.AddDays(apart))
                orderby t.Date descending, t.Id
                select t).ToListAsync(ct);
    }
}
