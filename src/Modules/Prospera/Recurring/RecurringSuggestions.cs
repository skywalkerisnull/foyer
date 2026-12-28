using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Recurring;

/// <summary>Something that seems to recur, and the category most of its transactions have.</summary>
public sealed record FoundSuggestion(Suggestion Suggestion, RecurringKind Kind, Guid? CategoryId);

/// <summary>Finds what seems to recur in the household's last 13 months and isn't a recurring item yet.</summary>
public sealed class RecurringSuggestions(ProsperaDbContext db, HouseholdClock clock, HomeChoices home)
{
    private const int HistoryMonths = 13;

    private sealed record Row(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string MatchText, Guid? CategoryId, Guid? TransferId, Guid? TransferAccountId);

    /// <summary>Income, then bills, then transfers; what comes to the most a week first.</summary>
    public async Task<IReadOnlyList<FoundSuggestion>> FindAsync(CancellationToken ct)
    {
        var today = clock.Today();
        var (match, alike) = (PaymentMatch.Of(home), AmountsAlike.Of(home));
        var from = today.AddMonths(-HistoryMonths);
        var open = await db.Accounts.Where(a => a.ClosedOn == null).ToDictionaryAsync(a => a.Id, a => a.Kind, ct);
        var rows = await db.Transactions.Where(t => t.Date >= from)
            .Select(t => new Row(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.CategoryId, t.TransferId, t.TransferAccountId)).ToListAsync(ct);
        var categories = await db.Categories.Where(c => !c.Archived).ToDictionaryAsync(c => c.Id, c => c.Kind, ct);
        var chosen = (await db.RecurringExceptions.Where(x => x.TransactionId != null).Select(x => x.TransactionId!.Value).ToListAsync(ct)).ToHashSet();
        var keys = rows.Select(r => (r.AccountId, Key: RecurringDetector.KeyOf(r.MatchText))).ToHashSet();
        var items = (await db.RecurringItems.AsNoTracking().ToListAsync(ct))
            .Select(i => (i.AccountId, Dues: RecurringOccurrences.ToDues(i), Key: RecurringDetector.KeyOf(i.MatchText), i.Kind))
            // An item with the whole description is about that one alone: "RATES" isn't the "RATES UNIT 4" of another property.
            .Select(i => (i.AccountId, i.Dues, i.Key, Whole: i.Kind != RecurringKind.Transfer && keys.Contains((i.AccountId, i.Key)))).ToList();
        // An item is paid by one transaction at a time, so of two on one day it explains only the nearest in amount.
        var known = chosen;
        foreach (var item in items.OrderByDescending(i => i.Whole))
        {
            var explained = rows.Where(r => r.AccountId == item.AccountId && !known.Contains(r.Id) && item.Dues.Any(due => Explains(due, item.Key, item.Whole, r, match))).GroupBy(r => r.Date);
            known.UnionWith([.. explained.Select(day => day.MinBy(r => item.Dues.Min(due => Math.Abs(r.AmountCents - due.PlannedCents)))!.Id)]);
        }

        bool IsKnown(Row row) => known.Contains(row.Id);

        var payments = rows.Where(r => r.TransferId is null && r.TransferAccountId is null && open.TryGetValue(r.AccountId, out var kind) && !IsLoanCost(kind, r) && !IsKnown(r)).ToList();
        var byKey = payments.ToLookup(r => (r.AccountId, RecurringDetector.KeyOf(r.MatchText)));
        var everything = rows.Select(ToSeen).ToList();
        var found = RecurringDetector.Suggest([.. payments.Select(ToSeen)], alike, everything).Select(s =>
        {
            var kind = s.AmountCents > 0 ? RecurringKind.Income : RecurringKind.Bill;
            var wanted = kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending;
            var category = byKey[(s.AccountId, s.Key)].Where(r => r.CategoryId is { } id && categories.TryGetValue(id, out var k) && k == wanted)
                .GroupBy(r => r.CategoryId).MaxBy(g => g.Count())?.Key;
            return new FoundSuggestion(s, kind, category);
        });
        var transfers = RecurringDetector.SuggestTransfers([.. Transfers(rows, IsKnown).Where(t => open.ContainsKey(t.Seen.AccountId) && open.ContainsKey(t.OtherAccountId))], alike, everything)
            .Select(s => new FoundSuggestion(s, RecurringKind.Transfer, null));

        var dismissed = (await db.RecurringDismissals.AsNoTracking().ToListAsync(ct)).Select(d => (d.AccountId, d.Key)).ToHashSet();
        // One that should have come again by now has stopped.
        return [.. found.Concat(transfers).Where(f => !dismissed.Contains((f.Suggestion.AccountId, f.Suggestion.Key)) && f.Suggestion.NextDue >= today.AddDays(-match.LateDays))
            .OrderBy(f => f.Kind).ThenByDescending(f => WeeklyCents(f.Suggestion)).ThenBy(f => f.Suggestion.Key, StringComparer.Ordinal)];
    }

    /// <summary>Each confirmed transfer once: from the account the money left, or the only one with a transaction.</summary>
    private static IEnumerable<(Guid OtherAccountId, Seen Seen)> Transfers(List<Row> rows, Func<Row, bool> isKnown)
    {
        foreach (var row in rows.Where(r => r.TransferAccountId is not null && !isKnown(r))) yield return (row.TransferAccountId!.Value, ToSeen(row));
        foreach (var pair in rows.Where(r => r.TransferId is not null).GroupBy(r => r.TransferId))
        {
            // The other side of one near the start may be from before it.
            if (pair.FirstOrDefault(r => r.AmountCents < 0) is { } paid && pair.FirstOrDefault(r => r.AmountCents > 0) is { } received && !isKnown(paid) && !isKnown(received))
            {
                yield return (received.AccountId, ToSeen(paid));
            }
        }
    }

    /// <summary>With the whole description, whatever the amount: after a price rise the old payments are still the same item's.</summary>
    private static bool Explains(ItemDue item, string key, bool whole, Row row, PaymentMatch match) => whole
        ? key == RecurringDetector.KeyOf(row.MatchText) && Math.Sign(item.PlannedCents) == Math.Sign(row.AmountCents)
        : OccurrenceMatcher.Recognises(item, new(row.Id, row.AccountId, row.Date, row.AmountCents, row.MatchText), match);

    /// <summary>Interest and fees added to a loan are no bill: its repayments pay for them.</summary>
    private static bool IsLoanCost(AccountKind kind, Row row) =>
        row.AmountCents < 0 && kind is (AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan);

    private static Seen ToSeen(Row row) => new(row.AccountId, row.Date, row.AmountCents, row.MatchText, row.Id);

    private static long WeeklyCents(Suggestion s) =>
        BudgetCalendar.WeeklyEquivalent(Math.Abs(s.AmountCents), new Forecasting.Schedule(s.Frequency, s.NextDue).PerYear, s.AmountCents < 0);
}
