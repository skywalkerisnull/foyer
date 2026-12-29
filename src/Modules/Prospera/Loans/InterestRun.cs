using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting.Checks;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Reconciliations;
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
        var entries = (await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date <= today).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => new Entry(t.Date, t.AmountCents));

        var stated = (await db.RecordedValues.AsNoTracking().Where(v => ids.Contains(v.AccountId) && v.Date <= today).OrderBy(v => v.Date).Select(v => new { v.AccountId, v.Date, v.AmountCents }).ToListAsync(ct))
            .ToLookup(v => v.AccountId, v => new Entry(v.Date, v.AmountCents));
        // The check holds a statement against the end of its day. What a reconciliation left for the next statement, though
        // dated by then, is added back, or the two would look apart when they aren't.
        var carried = new Dictionary<(Guid, DateOnly), long>();
        foreach (var statement in (await db.StatementsAsync(ids, ct)).SelectMany(s => s))
        {
            var from = DateOnly.FromDayNumber(Math.Max(0, statement.Date.DayNumber - DifferenceFinder.RepeatDays));
            carried[(statement.AccountId, statement.Date)] = await db.Transactions
                .Where(t => t.AccountId == statement.AccountId && t.Date >= from && t.Date <= statement.Date
                    && db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished && r.StatementDate > statement.Date && t.Date <= r.StatementDate)))
                .SumAsync(t => (long?)t.AmountCents, ct) ?? 0;
        }

        var lines = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => t.AccountId == id && t.Date <= today && t.TransferId == null && t.TransferAccountId == null))
                           join t in db.Transactions on l.TransactionId equals t.Id
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           orderby l.Date, l.TransactionId, l.Part
                           select new LoanLine(l.TransactionId, l.Part > 0, l.Date, l.AmountCents, t.MatchText, c!.Name)).ToListAsync(ct);
        var (charges, corrections) = InterestTransactions.Find(lines);
        if (charges.Count == 0) return new(InterestCheckBlock.NoCharges, null, [], []);

        var check = InterestChecker.Check(new(Ledger(loan), [.. offsets.Select(o => Ledger(o) with { Linked = [.. DaysOf(o)], Elsewhere = [.. elsewhere[o.Id]] })], [.. terms.Rates.OrderBy(s => s.From).Select(s => new RateStep(s.From, s.RateBp))],
            terms.ChargeDay, charges, corrections, entries[id].Max(e => e.On), terms.FixedUntil));
        return new(default, check, offsets, [.. terms.Offsets.Where(o => named.Contains(o.OffsetId))]);

        IEnumerable<DaySpan> DaysOf(AccountEntity account) => terms.Offsets.Where(o => o.OffsetId == account.Id && (account.Kind.HoldsCash() || o.To is not null)).Select(o => o.Days);

        Ledger Ledger(AccountEntity account)
        {
            var own = entries[account.Id].ToList();
            // Even a few days after an open account's last transaction, its next file may have something.
            return new(account.Id, account.OpeningDate, account.OpeningBalanceCents, own,
                account.ClosedOn is null ? own.Select(e => e.On).Concat(stated[account.Id].Select(s => s.On)).Append(account.OpeningDate).Max() : null,
                [.. stated[account.Id].Select(s => s with { Cents = s.Cents + carried.GetValueOrDefault((account.Id, s.On)) })]);
        }
    }
}
