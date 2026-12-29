using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.Server.Recurring;

/// <summary>A bill that is still to be paid on a date.</summary>
/// <param name="What">The item; for a likely one, the transaction that paid it last.</param>
/// <param name="PlannedCents">What it is down for, more than zero.</param>
/// <param name="Last">When it was last paid, if that is known.</param>
/// <param name="IsLikely">Found in the transactions, and nobody has added it.</param>
/// <param name="RemindDays">As <see cref="RecurringItemEntity.RemindDays"/>.</param>
/// <param name="TimeZone">The zone its date is in, when it has one of its own.</param>
/// <param name="Owners">Whose the account is that pays it.</param>
public sealed record ComingBill(
    Guid What, DateOnly Due, string Name, long PlannedCents, bool Varies, Frequency Frequency, LastPayment? Last, bool IsLikely, short? RemindDays, string? TimeZone, IReadOnlyList<Guid> Owners)
{
    /// <summary>What it is likely to come to: last time's amount when it's another each time.</summary>
    public long SizeCents => Varies && Last is { } last ? Math.Abs(last.Cents) : PlannedCents;
}

/// <summary>The bills of the next weeks that nothing has paid yet, those nobody has added too.</summary>
public sealed class ComingBills(ProsperaDbContext db, RecurringOccurrences occurrences, RecurringSuggestions suggestions, HouseholdClock clock)
{
    /// <summary>How many days ahead of the household's, or behind, a person's date or a bill's own can be.</summary>
    private const int DaysApart = 2;

    public async Task<IReadOnlyList<ComingBill>> FindAsync(CancellationToken ct)
    {
        var today = clock.Today();
        var (from, to) = (today.AddDays(-DaysApart), today.AddDays(RecurringItemEntity.RemindDaysMax + DaysApart));
        var due = (await occurrences.BetweenAsync(from, to, ct)).Where(o => o.Item.Kind == RecurringKind.Bill && o.Occurrence is { IsOwing: true, Ahead: null }).ToList();
        var found = (await suggestions.FindAsync(ct)).Where(f => f.Kind == RecurringKind.Bill && f.Suggestion.NextDue >= from && f.Suggestion.NextDue <= to).ToList();
        if (due.Count + found.Count == 0) return [];
        var past = await occurrences.PastAsync([.. due.Select(o => o.Item).DistinctBy(i => i.Id)], ct);
        var owners = (await db.Accounts.AsNoTracking().Include(a => a.Shares).ToListAsync(ct)).ToDictionary(a => a.Id, a => (IReadOnlyList<Guid>)[.. a.Shares.Select(s => s.PersonId)]);
        return
        [
            .. due.Select(o => new ComingBill(o.Item.Id, o.Occurrence.Due, o.Item.Name, Math.Abs(o.Occurrence.PlannedCents), o.Item.AmountOn(o.Occurrence.Due).Varies, o.Item.Frequency,
                past.Last.GetValueOrDefault(o.Item.Id), false, o.Item.RemindDays, o.Item.TimeZone, owners[o.Item.AccountId])),
            .. found.Select(f => f.Suggestion).Select(s => new ComingBill(s.Evidence[^1].Id, s.NextDue, BillWords.NameOf(s.Text), Math.Abs(s.AmountCents), s.Varies, s.Frequency,
                new(s.Evidence[^1].Id, s.Evidence[^1].Date, s.Evidence[^1].AmountCents), true, null, null, owners[s.AccountId])),
        ];
    }
}
