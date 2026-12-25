using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Recurring;

/// <summary>An occurrence with the item it is of, whose accounts are loaded.</summary>
public sealed record ItemOccurrence(RecurringItemEntity Item, DueOccurrence Occurrence);

/// <summary>What is due in a period and what became of it, from the stored items, transactions and corrections.</summary>
public sealed class RecurringOccurrences(ProsperaDbContext db, HouseholdClock clock)
{
    /// <summary>Every item, with its accounts.</summary>
    public Task<List<RecurringItemEntity>> ItemsAsync(CancellationToken ct) =>
        db.RecurringItems.AsNoTracking().Include(i => i.Account).Include(i => i.OtherAccount).ToListAsync(ct);

    /// <summary>
    /// The occurrences due in a period, by date then item name. Every item takes part in the matching, because two may be
    /// after the same transaction, so ask for all and leave out what isn't wanted.
    /// </summary>
    public async Task<IReadOnlyList<ItemOccurrence>> BetweenAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var items = (await ItemsAsync(ct)).ToDictionary(i => i.Id);
        var (first, last) = (Shift(from, -OccurrenceMatcher.Margin), Shift(to, OccurrenceMatcher.Margin));
        var dues = items.Values.SelectMany(i => i.Schedule.Between(first, last).Select(due => ToDue(i, due))).ToList();
        if (dues.Count == 0) return [];

        var scheduled = dues.Select(d => (d.ItemId, d.Due)).ToHashSet();
        var corrections = await db.RecurringExceptions.AsNoTracking().ToListAsync(ct);
        // One for a date outside the period still keeps its transaction from paying anything else.
        var exceptions = corrections.Where(c => scheduled.Contains((c.ItemId, c.Due)) || items[c.ItemId].Schedule.CountBetween(c.Due, c.Due) > 0)
            .Select(c => new OccurrenceException(c.ItemId, c.Due, c.Kind, c.TransactionId)).ToList();
        var occurrences = OccurrenceMatcher.Match(dues, await CandidatesAsync(first, last, ct), exceptions, clock.Today());
        return [.. occurrences.Where(o => o.Due >= from && o.Due <= to).Select(o => new ItemOccurrence(items[o.ItemId], o))
            .OrderBy(o => o.Occurrence.Due).ThenBy(o => o.Item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Item.Id)];
    }

    public static ItemDue ToDue(RecurringItemEntity item, DateOnly due) => new(item.Id, due, item.AmountCents, item.Varies, item.AccountId, item.MatchText);

    /// <summary>The transactions that may pay something due between two dates, and those chosen by hand, whenever they were.</summary>
    private Task<List<Candidate>> CandidatesAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var (from, to) = (Shift(first, -OccurrenceMatcher.DaysBefore), Shift(last, OccurrenceMatcher.DaysAfter));
        return db.Transactions
            .Where(t => (t.Date >= from && t.Date <= to
                    && db.RecurringItems.Any(i => i.AccountId == t.AccountId && i.AmountCents < 0 == t.AmountCents < 0 && t.MatchText.Contains(i.MatchText)))
                || db.RecurringExceptions.Any(x => x.TransactionId == t.Id))
            .Select(t => new Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct);
    }

    private static DateOnly Shift(DateOnly day, int days) => DateOnly.FromDayNumber(Math.Clamp(day.DayNumber + days, 0, DateOnly.MaxValue.DayNumber));
}
