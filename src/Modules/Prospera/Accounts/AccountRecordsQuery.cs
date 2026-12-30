using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Accounts;

/// <summary>Reads how far accounts' transactions go.</summary>
public static class AccountRecordsQuery
{
    /// <summary>For each of these accounts that is open and whose balance comes from transactions, by id.</summary>
    public static async Task<IReadOnlyDictionary<Guid, AccountRecords>> AccountRecordsAsync(
        this ProsperaDbContext db, IReadOnlyCollection<Guid> accountIds, DateOnly today, RecordDays by, CancellationToken ct)
    {
        var opened = await db.Accounts.Where(a => accountIds.Contains(a.Id) && a.ClosedOn == null && a.Source == BalanceSource.Transactions)
            .Select(a => new { a.Id, a.OpeningDate }).ToListAsync(ct);
        var ids = opened.Select(a => a.Id).ToList();
        var past = db.Transactions.Where(t => ids.Contains(t.AccountId) && t.Date <= today);
        var latest = await past.GroupBy(t => t.AccountId).Select(g => g.Max(t => t.Date)).ToListAsync(ct);
        var covered = await db.FeedAccounts.Where(f => f.CoveredTo != null && f.AccountId != null && ids.Contains(f.AccountId.Value)).ToDictionaryAsync(f => f.AccountId!.Value, f => f.CoveredTo, ct);
        if (latest.Count == 0) return opened.ToDictionary(a => a.Id, a => AccountRecords.Of(a.OpeningDate, [], today, by, covered.GetValueOrDefault(a.Id)));

        // Enough for the account whose latest is the earliest; the rule leaves out what the others don't need.
        var from = DateOnly.FromDayNumber(Math.Max(0, latest.Min().DayNumber - Math.Max(by.Window, AccountRecords.SlowWindow)));
        var days = (await past.Where(t => t.Date >= from).Select(t => new { t.AccountId, t.Date }).Distinct().ToListAsync(ct)).ToLookup(t => t.AccountId, t => t.Date);
        return opened.ToDictionary(a => a.Id, a => AccountRecords.Of(a.OpeningDate, days[a.Id], today, by, covered.GetValueOrDefault(a.Id)));
    }
}
