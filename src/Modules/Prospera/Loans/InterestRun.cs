using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Transactions;
using DaySpan = Prospera.Forecasting.DaySpan;
using RateStep = Prospera.Forecasting.RateStep;

namespace Prospera.Server.Loans;

/// <summary>The terms a loan's interest is checked by: its own, or some that are only on offer.</summary>
internal sealed record CheckedTerms(IReadOnlyList<EnteredRate> Rates, IReadOnlyList<AccountOffsetEntity> Offsets, int ChargeDay, DateOnly? FixedUntil);

/// <param name="Check">Null when there is nothing to check, which the block says.</param>
/// <param name="Offsets">The accounts that were counted.</param>
/// <param name="Periods">When.</param>
internal sealed record InterestFound(InterestCheckBlock Block, InterestCheck? Check, IReadOnlyCollection<AccountEntity> Offsets, IReadOnlyList<AccountOffsetEntity> Periods);

/// <summary>Reads what a check of a loan's interest needs, and makes it. The caller has begun a transaction that sees one moment.</summary>
internal sealed class InterestRun(ProsperaDbContext db, DateOnly today)
{
    /// <param name="loan">One whose balance comes from its transactions.</param>
    /// <param name="terms">With one rate or more.</param>
    public async Task<InterestFound> CheckAsync(AccountEntity loan, CheckedTerms terms, CancellationToken ct)
    {
        var id = loan.Id;
        // Its offsets at any time. One that is closed since still held what it held, and one that became something else was one for its time.
        var named = terms.Offsets.Where(o => !(o.From > today)).Select(o => o.OffsetId).ToHashSet();
        var ended = terms.Offsets.Where(o => o.To is not null).Select(o => o.OffsetId).ToHashSet();
        var offsets = await db.Accounts.AsNoTracking().Where(a => named.Contains(a.Id) && (a.Kind == AccountKind.Transaction || a.Kind == AccountKind.Savings || a.Kind == AccountKind.Offset || ended.Contains(a.Id)) && a.Source == BalanceSource.Transactions).OrderBy(a => a.Id).ToListAsync(ct);
        var elsewhere = (await db.AccountOffsets.AsNoTracking().Where(o => named.Contains(o.OffsetId) && o.LoanId != id).ToListAsync(ct)).ToLookup(o => o.OffsetId, o => o.Days);
        var ids = offsets.Select(o => o.Id).Append(id).ToList();
        var ledgers = await AccountLedgers.ReadAsync(db, ids, today, ct);
        var lines = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => t.AccountId == id && t.Date <= today && t.TransferId == null && t.TransferAccountId == null))
                           join t in db.Transactions on l.TransactionId equals t.Id
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           orderby l.Date, l.TransactionId, l.Part
                           select new LoanLine(l.TransactionId, l.Part > 0, l.Date, l.AmountCents, t.MatchText, c!.Name)).ToListAsync(ct);
        var (charges, corrections) = InterestTransactions.Find(lines);
        if (charges.Count == 0) return new(InterestCheckBlock.NoCharges, null, [], []);

        var check = InterestChecker.Check(new(Ledger(loan), [.. offsets.Select(o => Ledger(o) with { Linked = [.. DaysOf(o)], Elsewhere = [.. elsewhere[o.Id]] })], [.. terms.Rates.OrderBy(s => s.From).Select(s => new RateStep(s.From, s.RateBp))],
            terms.ChargeDay, charges, corrections, ledgers.LastEntry(id), terms.FixedUntil));
        return new(default, check, offsets, [.. terms.Offsets.Where(o => named.Contains(o.OffsetId))]);

        IEnumerable<DaySpan> DaysOf(AccountEntity account) => terms.Offsets.Where(o => o.OffsetId == account.Id && (account.Kind.HoldsCash() || o.To is not null)).Select(o => o.Days);

        Ledger Ledger(AccountEntity account) => ledgers.Of(account);
    }
}
