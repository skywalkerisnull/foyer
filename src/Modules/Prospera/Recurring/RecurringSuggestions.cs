using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Recurring;

/// <summary>Something that seems to recur, and the category most of its transactions have.</summary>
public sealed record FoundSuggestion(Suggestion Suggestion, RecurringKind Kind, Guid? CategoryId);

/// <summary>What was found last, for everyone, and when. Several pages ask for it at each visit, and it takes reading four years of transactions.</summary>
internal sealed class SuggestionsMemory
{
    private const string What = "prospera.suggestions";

    /// <summary>One at a time: after a change every open page asks at once.</summary>
    internal SemaphoreSlim Turn { get; } = new(1);

    internal (HouseholdMoment Moment, IReadOnlyList<FoundSuggestion> Found)? Last { get; private set; }

    /// <summary>This home's.</summary>
    internal static SuggestionsMemory Of(HomeMemory memory) => memory.Of(What, () => new SuggestionsMemory());

    internal void Keep(HomeMemory memory, HouseholdMoment moment, IReadOnlyList<FoundSuggestion> found)
    {
        Last = (moment, found);
        memory.Weighs(What, this, 2_000L * found.Count);
    }
}

/// <summary>Finds what seems to recur in the household's last 13 months, or for bills that come seldom its last four years, and isn't a recurring item yet.</summary>
public sealed class RecurringSuggestions(ProsperaDbContext db, HouseholdMoments moments, HomeMemory homes, HomeChoices home)
{
    private const int HistoryMonths = 13;

    private sealed record Row(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string MatchText, Guid? CategoryId, Guid? TransferId, Guid? TransferAccountId);

    /// <summary>
    /// How far back it looks for bills that come seldom: four yearly ones. Only for those, since what stopped or changed long ago would hide what goes on now.
    /// </summary>
    private const int LongHistoryMonths = 49;
    private const int SeldomSeen = 4;

    /// <summary>What a look at some of the transactions goes by.</summary>
    private sealed record Look(
        DateOnly Today, PaymentMatch Match, AmountsAlike Alike, IReadOnlyDictionary<Guid, AccountKind> Open, IReadOnlyDictionary<Guid, CategoryKind> Categories,
        IReadOnlyList<RecurringItemEntity> Items, IReadOnlySet<Guid> Chosen, IReadOnlySet<(Guid AccountId, string Key)> Dismissed);

    /// <summary>Income, then bills, then transfers; what comes to the most a week first. Remembered until any record, the date or a setting changes, and shared: never change one.</summary>
    public async Task<IReadOnlyList<FoundSuggestion>> FindAsync(CancellationToken ct)
    {
        var (now, memory) = (await moments.NowAsync(ct), SuggestionsMemory.Of(homes));
        if (memory.Last is { } last && last.Moment == now) return last.Found;
        await memory.Turn.WaitAsync(ct);
        try
        {
            if (memory.Last is { } meanwhile && meanwhile.Moment == now) return meanwhile.Found;
            var found = await FindAsync(now.Today, ct);
            // Kept with the moment from before it was read: a change since then has it worked out again.
            memory.Keep(homes, now, found);
            return found;
        }
        finally
        {
            memory.Turn.Release();
        }
    }

    private async Task<IReadOnlyList<FoundSuggestion>> FindAsync(DateOnly today, CancellationToken ct)
    {
        var from = today.AddMonths(-LongHistoryMonths);
        // Always in one order, so that of two alike on one day a suggestion is always known by the same one.
        var rows = await db.Transactions.Where(t => t.Date >= from).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new Row(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.CategoryId, t.TransferId, t.TransferAccountId)).ToListAsync(ct);
        var look = new Look(today, PaymentMatch.Of(home), AmountsAlike.Of(home),
            await db.Accounts.Where(a => a.ClosedOn == null).ToDictionaryAsync(a => a.Id, a => a.Kind, ct),
            await db.Categories.Where(c => !c.Archived).ToDictionaryAsync(c => c.Id, c => c.Kind, ct),
            await db.RecurringItems.AsNoTracking().ToListAsync(ct),
            (await db.RecurringExceptions.Where(x => x.TransactionId != null).Select(x => x.TransactionId!.Value).ToListAsync(ct)).ToHashSet(),
            (await db.RecurringDismissals.AsNoTracking().ToListAsync(ct)).Select(d => (d.AccountId, d.Key)).ToHashSet());

        var recently = today.AddMonths(-HistoryMonths);
        var found = FindIn([.. rows.Where(r => r.Date >= recently)], look, seldom: false);
        var already = found.Select(f => (f.Suggestion.AccountId, f.Suggestion.Key)).ToHashSet();
        return [.. found.Concat(FindIn(rows, look, seldom: true).Where(f => !already.Contains((f.Suggestion.AccountId, f.Suggestion.Key))))
            .OrderBy(f => f.Kind).ThenByDescending(f => WeeklyCents(f.Suggestion)).ThenBy(f => f.Suggestion.Key, StringComparer.Ordinal)];
    }

    /// <param name="seldom">Only bills that come quarterly or less often, each by its latest few payments.</param>
    private static List<FoundSuggestion> FindIn(List<Row> rows, Look look, bool seldom)
    {
        var (open, categories, match) = (look.Open, look.Categories, look.Match);
        var keys = rows.Select(r => (r.AccountId, Key: RecurringDetector.KeyOf(r.MatchText))).ToHashSet();
        var items = look.Items
            .Select(i => (i.AccountId, Dues: RecurringOccurrences.ToDues(i), Key: RecurringDetector.KeyOf(i.MatchText), i.Kind))
            // An item with the whole description is about that one alone: "RATES" isn't the "RATES UNIT 4" of another property.
            .Select(i => (i.AccountId, i.Dues, i.Key, Whole: i.Kind != RecurringKind.Transfer && keys.Contains((i.AccountId, i.Key)))).ToList();
        // An item is paid by one transaction at a time, so of two on one day it explains only the nearest in amount.
        var known = look.Chosen.ToHashSet();
        foreach (var item in items.OrderByDescending(i => i.Whole))
        {
            var explained = rows.Where(r => r.AccountId == item.AccountId && !known.Contains(r.Id) && item.Dues.Any(due => Explains(due, item.Key, item.Whole, r, match))).GroupBy(r => r.Date);
            known.UnionWith([.. explained.Select(day => day.MinBy(r => item.Dues.Min(due => Math.Abs(r.AmountCents - due.PlannedCents)))!.Id)]);
        }

        bool IsKnown(Row row) => known.Contains(row.Id);

        var payments = rows.Where(r => r.TransferId is null && r.TransferAccountId is null && open.TryGetValue(r.AccountId, out var kind) && !IsLoanCost(kind, r) && !IsKnown(r)).ToList();
        if (seldom) payments = [.. payments.Where(r => r.AmountCents < 0).GroupBy(r => (r.AccountId, RecurringDetector.KeyOf(r.MatchText))).SelectMany(LatestDays)];
        var byKey = payments.ToLookup(r => (r.AccountId, RecurringDetector.KeyOf(r.MatchText)));
        var everything = rows.Select(ToSeen).ToList();
        var found = RecurringDetector.Suggest([.. payments.Select(ToSeen)], look.Alike, everything).Select(s =>
        {
            var kind = s.AmountCents > 0 ? RecurringKind.Income : RecurringKind.Bill;
            var wanted = kind == RecurringKind.Income ? CategoryKind.Income : CategoryKind.Spending;
            var category = byKey[(s.AccountId, s.Key)].Where(r => r.CategoryId is { } id && categories.TryGetValue(id, out var k) && k == wanted)
                .GroupBy(r => r.CategoryId).MaxBy(g => g.Count())?.Key;
            return new FoundSuggestion(s, kind, category);
        });
        found = seldom
            ? found.Where(f => f.Suggestion.Frequency.IsSeldom())
            : found.Concat(RecurringDetector.SuggestTransfers([.. Transfers(rows, IsKnown).Where(t => open.ContainsKey(t.Seen.AccountId) && open.ContainsKey(t.OtherAccountId))], look.Alike, everything)
                .Select(s => new FoundSuggestion(s, RecurringKind.Transfer, null)));

        // One that should have come again by now has stopped.
        return [.. found.Where(f => !look.Dismissed.Contains((f.Suggestion.AccountId, f.Suggestion.Key)) && f.Suggestion.NextDue >= look.Today.AddDays(-match.LateDays))];
    }

    /// <summary>What was paid on the latest few days something was.</summary>
    private static IEnumerable<Row> LatestDays(IEnumerable<Row> payments) => payments.GroupBy(r => r.Date).OrderByDescending(day => day.Key).Take(SeldomSeen).SelectMany(day => day);

    /// <summary>Each confirmed transfer once: from the account the money left, or the only one with a transaction.</summary>
    private static IEnumerable<(Guid OtherAccountId, Seen Seen)> Transfers(List<Row> rows, Func<Row, bool> isKnown)
    {
        foreach (var row in rows.Where(r => r.TransferAccountId is not null && !isKnown(r))) yield return (row.TransferAccountId!.Value, ToSeen(row));
        foreach (var pair in rows.Where(r => r.TransferId is not null).GroupBy(r => r.TransferId))
        {
            // The other side of one near the start may be from before it.
            if (pair.FirstOrDefault(r => r.AmountCents < 0) is { } paid && pair.FirstOrDefault(r => r.AmountCents > 0) is { } received && !StraightThrough.Is(paid.AccountId, received.AccountId) && !isKnown(paid) && !isKnown(received))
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
