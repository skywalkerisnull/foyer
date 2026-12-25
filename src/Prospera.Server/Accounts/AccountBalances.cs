using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Accounts;

/// <summary>An account's balance on a date, and the date of the recorded value it is from, if it is from one.</summary>
internal sealed record AccountBalance(long Cents, DateOnly? ValueDate);

/// <summary>Works out balances from opening balances, transactions and recorded values, in two queries however many accounts.</summary>
public sealed class AccountBalances(ProsperaDbContext db)
{
    /// <summary>
    /// Every account's balance at the end of a date. An account that wasn't open then is absent: before its opening date, or
    /// its first value when its balance comes from values, and after its closing date.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, long>> AsOfAsync(DateOnly date, CancellationToken ct) =>
        (await DetailAsync(db.Accounts, date, ct)).ToDictionary(b => b.Key, b => b.Value.Cents);

    /// <summary>The same for the accounts given, with the date of the value each balance is from.</summary>
    internal async Task<IReadOnlyDictionary<Guid, AccountBalance>> DetailAsync(IQueryable<AccountEntity> accounts, DateOnly date, CancellationToken ct)
    {
        var fromTransactions = await accounts
            .Where(a => a.Source == BalanceSource.Transactions && a.OpeningDate <= date && (a.ClosedOn == null || a.ClosedOn >= date))
            .Select(a => new
            {
                a.Id,
                Cents = a.OpeningBalanceCents + db.Transactions.Where(t => t.AccountId == a.Id && t.Date <= date).Sum(t => t.AmountCents),
            })
            .ToListAsync(ct);
        var fromValues = await accounts
            .Where(a => a.Source == BalanceSource.Values && (a.ClosedOn == null || a.ClosedOn >= date))
            .SelectMany(a => db.RecordedValues.Where(v => v.AccountId == a.Id && v.Date <= date).OrderByDescending(v => v.Date).Take(1))
            .ToListAsync(ct);
        return fromTransactions.Select(b => KeyValuePair.Create(b.Id, new AccountBalance(b.Cents, null)))
            .Concat(fromValues.Select(v => KeyValuePair.Create(v.AccountId, new AccountBalance(v.AmountCents, v.Date))))
            .ToDictionary();
    }

    /// <summary>Everything recorded on the accounts up to a date, for when many days' balances are wanted.</summary>
    internal async Task<IReadOnlyDictionary<Guid, AccountHistory>> HistoryAsync(IQueryable<AccountEntity> accounts, DateOnly to, CancellationToken ct)
    {
        var all = await accounts.Select(a => new { a.Id, a.Source, a.OpeningDate, a.OpeningBalanceCents, a.ClosedOn }).ToListAsync(ct);
        var ids = all.Select(a => a.Id).ToList();
        var moved = (await db.Transactions.Where(t => ids.Contains(t.AccountId) && t.Date <= to).GroupBy(t => new { t.AccountId, t.Date })
            .Select(g => new { g.Key.AccountId, g.Key.Date, Cents = g.Sum(t => t.AmountCents) }).ToListAsync(ct)).ToLookup(t => t.AccountId);
        var values = (await db.RecordedValues.AsNoTracking().Where(v => ids.Contains(v.AccountId) && v.Date <= to).ToListAsync(ct)).ToLookup(v => v.AccountId);
        return all.ToDictionary(a => a.Id, a =>
        {
            if (a.Source == BalanceSource.Values) return new AccountHistory(true, 0, a.ClosedOn, [.. values[a.Id].OrderBy(v => v.Date).Select(v => (v.Date, v.AmountCents))]);
            var days = new List<(DateOnly, long)>();
            var cents = a.OpeningBalanceCents;
            if (a.OpeningDate <= to && moved[a.Id].All(t => t.Date > a.OpeningDate)) days.Add((a.OpeningDate, cents));
            foreach (var day in moved[a.Id].OrderBy(t => t.Date)) days.Add((day.Date, cents += day.Cents));
            return new AccountHistory(false, a.OpeningBalanceCents, a.ClosedOn, days);
        });
    }
}
