using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Data;
using Prospera.Server.Loans;

namespace Prospera.Server.Savings;

/// <summary>
/// The only place that says which balances are a bank's own, and not one that somebody typed or that was worked out here. What an account has paid is only told
/// where one of them agrees with the account.
/// </summary>
internal static class BankBalances
{
    /// <summary>
    /// The balances of finished statements, and those that the files of confirmed imports gave. An import that was removed says nothing any more. Whether one agrees
    /// is for the reader to work out each time, so a correction since takes the proof away by itself.
    /// </summary>
    public static async Task<ILookup<Guid, Entry>> ReadAsync(ProsperaDbContext db, IReadOnlyList<AccountEntity> accounts, AccountLedgers ledgers, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.Id).ToArray();
        var files = await db.Imports.AsNoTracking().Where(i => i.AccountId != null && ids.Contains(i.AccountId.Value) && i.State == ImportState.Confirmed && i.BankBalanceOn != null)
            .Select(i => new { AccountId = i.AccountId!.Value, On = i.BankBalanceOn!.Value, Cents = i.BankBalanceCents!.Value }).ToListAsync(ct);
        return files.Select(f => (f.AccountId, Balance: new Entry(f.On, f.Cents))).Concat(ids.SelectMany(id => ledgers.FinishedOf(id).Select(s => (AccountId: id, Balance: s)))).ToLookup(b => b.AccountId, b => b.Balance);
    }
}
