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
}
