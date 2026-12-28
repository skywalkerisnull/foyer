using Microsoft.EntityFrameworkCore;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Recurring;

namespace Prospera.Server.Forecasts;

public sealed partial class PlanBuilder
{
    /// <summary>
    /// How often each item was paid from 1 July to the start, before its first due date: that is only when it was entered, and
    /// the first tax year needs the whole year. The account's transactions say how far back it goes, whatever their amounts.
    /// Where they begin after 1 July and it is there from their beginning, or there are none, it is assumed since 1 July.
    /// </summary>
    private async Task<Dictionary<Guid, (int Times, bool Assumed)>> BeforeAsync(IReadOnlyList<RecurringItemEntity> items, DateOnly start, CancellationToken ct)
    {
        var july = new DateOnly(start.Month >= 7 ? start.Year : start.Year - 1, 7, 1);
        // One that is first due more than a period ahead hasn't begun.
        var begun = items.Where(i => i.FirstDue <= Next(i, start)).ToList();
        var paid = new Dictionary<Guid, (int, bool)>();
        if (begun.Count == 0 || start == july) return paid;

        var accounts = begun.Select(i => i.AccountId).Distinct().ToList();
        var histories = await db.Transactions.Where(t => accounts.Contains(t.AccountId) && t.Date <= start).GroupBy(t => t.AccountId)
            .Select(g => new { g.Key, First = g.Min(t => t.Date) }).ToDictionaryAsync(g => g.Key, g => g.First, ct);
        var rows = (await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= july && t.Date <= start)
            .Select(t => new Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct)).ToLookup(t => t.AccountId);
        var match = occurrences.Match;
        foreach (var item in begun)
        {
            var due = RecurringOccurrences.ToDue(item, item.FirstDue) with { Varies = true };
            DateOnly? seen = rows[item.AccountId].Where(r => OccurrenceMatcher.Recognises(due, r, match)).Select(r => (DateOnly?)r.Date).Min();
            DateOnly? history = histories.TryGetValue(item.AccountId, out var first) ? first : null;
            var assumed = history is null || (history > july && seen <= Next(item, history.Value));
            if (seen is null && !assumed) continue;

            // It may have been paid late, though not by so much that the date before could be meant.
            var shown = seen?.AddDays(-Math.Min(match.DaysAfter, 364 / item.Schedule.PerYear / 2));
            var dates = item.Schedule.BackTo(assumed || shown < july ? july : shown!.Value).Where(d => d < start).ToList();
            if (dates.Count > 0) paid.Add(item.Id, (dates.Count, assumed && (shown is null || dates[^1] < shown)));
        }

        return paid;

        // A period after a day.
        static DateOnly Next(RecurringItemEntity item, DateOnly day) => new Schedule(item.Frequency, day).NextAfter(day)!.Value;
    }
}
