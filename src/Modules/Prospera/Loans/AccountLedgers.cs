using Microsoft.EntityFrameworkCore;
using Prospera.Forecasting.Checks;
using Prospera.Server.Data;
using Prospera.Server.Reconciliations;

namespace Prospera.Server.Loans;

/// <summary>What some accounts held and what moved in them, as the engine's checks of interest take it.</summary>
internal sealed class AccountLedgers
{
    private readonly ILookup<Guid, Entry> entries, stated, finished;
    private readonly Dictionary<(Guid, DateOnly), long> carried;

    private AccountLedgers(ILookup<Guid, Entry> entries, ILookup<Guid, Entry> stated, ILookup<Guid, Entry> finished, Dictionary<(Guid, DateOnly), long> carried) =>
        (this.entries, this.stated, this.finished, this.carried) = (entries, stated, finished, carried);

    public static async Task<AccountLedgers> ReadAsync(ProsperaDbContext db, IReadOnlyList<Guid> ids, DateOnly today, CancellationToken ct)
    {
        var entries = (await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date <= today).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => new Entry(t.Date, t.AmountCents));

        var stated = (await db.RecordedValues.AsNoTracking().Where(v => ids.Contains(v.AccountId) && v.Date <= today).OrderBy(v => v.Date).Select(v => new { v.AccountId, v.Date, v.AmountCents }).ToListAsync(ct))
            .ToLookup(v => v.AccountId, v => new Entry(v.Date, v.AmountCents));
        // The check holds a statement against the end of its day. What a reconciliation left for the next statement, though
        // dated by then, is added back, or the two would look apart when they aren't.
        var carried = new Dictionary<(Guid, DateOnly), long>();
        var statements = (await db.StatementsAsync(ids, ct)).SelectMany(s => s).ToList();
        foreach (var statement in statements)
        {
            var from = DateOnly.FromDayNumber(Math.Max(0, statement.Date.DayNumber - DifferenceFinder.RepeatDays));
            carried[(statement.AccountId, statement.Date)] = await db.Transactions
                .Where(t => t.AccountId == statement.AccountId && t.Date >= from && t.Date <= statement.Date
                    && db.ReconciliationTicks.Any(k => k.TransactionId == t.Id && db.Reconciliations.Any(r => r.Id == k.ReconciliationId && r.IsFinished && r.StatementDate > statement.Date && t.Date <= r.StatementDate)))
                .SumAsync(t => (long?)t.AmountCents, ct) ?? 0;
        }

        return new(entries, stated, statements.Where(s => s.Date <= today).ToLookup(s => s.AccountId, s => new Entry(s.Date, s.ClosingCents + carried[(s.AccountId, s.Date)])), carried);
    }

    /// <summary>The day of an account's last transaction. It has one.</summary>
    public DateOnly LastEntry(Guid account) => entries[account].Max(e => e.On);

    /// <summary>The balances of its finished statements, with what each left for the next.</summary>
    public IEnumerable<Entry> FinishedOf(Guid account) => finished[account];

    public Ledger Of(AccountEntity account)
    {
        var own = entries[account.Id].ToList();
        // Even a few days after an open account's last transaction, its next file may have something.
        return new(account.Id, account.OpeningDate, account.OpeningBalanceCents, own,
            account.ClosedOn is null ? own.Select(e => e.On).Concat(stated[account.Id].Select(s => s.On)).Append(account.OpeningDate).Max() : null,
            [.. stated[account.Id].Select(s => s with { Cents = s.Cents + carried.GetValueOrDefault((account.Id, s.On)) })]);
    }
}
