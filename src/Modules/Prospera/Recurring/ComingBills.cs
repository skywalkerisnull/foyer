using Frequency = Prospera.Forecasting.Frequency;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Recurring;

/// <summary>A bill that is still to be paid on a date.</summary>
/// <param name="What">The item; for a likely one, the transaction that paid it last.</param>
/// <param name="PlannedCents">What it is down for, more than zero.</param>
/// <param name="Last">When it was last paid, if that is known.</param>
/// <param name="IsLikely">Found in the transactions, and nobody has added it.</param>
/// <param name="RemindDays">As <see cref="RecurringItemEntity.RemindDays"/>.</param>
/// <param name="TimeZone">The zone its date is in, when it has one of its own.</param>
/// <param name="Owners">Whose the account is that pays it.</param>
/// <param name="Perhaps">A payment that may have been for it, which only a person can say (<see cref="EarlyPayments"/>).</param>
public sealed record ComingBill(
    Guid What, DateOnly Due, string Name, long PlannedCents, bool Varies, Frequency Frequency, LastPayment? Last, bool IsLikely, short? RemindDays, string? TimeZone, IReadOnlyList<Guid> Owners,
    LastPayment? Perhaps = null)
{
    /// <summary>For the last word on it: that it's due unless <see cref="Perhaps"/> was for it, and no question.</summary>
    public bool Unless { get; init; }

    /// <summary>What it is likely to come to: when it's another each time, the larger of what was planned and last time's.</summary>
    public long SizeCents => Varies && Last is { } last ? Math.Max(Math.Abs(last.Cents), PlannedCents) : PlannedCents;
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
        // From further back, for what the payments of the last weeks were for.
        var all = await occurrences.BetweenAsync(from.AddDays(-2 * RecurringItemEntity.RemindDaysMax), to, ct);
        var due = all.Where(o => o.Occurrence.Due >= from && o.Item.Kind == RecurringKind.Bill && o.Occurrence is { IsOwing: true, Ahead: null }).ToList();
        var found = (await suggestions.FindAsync(ct)).Where(f => f.Kind == RecurringKind.Bill && f.Suggestion.NextDue >= from && f.Suggestion.NextDue <= to).ToList();
        if (due.Count + found.Count == 0) return [];
        var past = await occurrences.PastAsync([.. due.Select(o => o.Item).DistinctBy(i => i.Id)], ct);
        var perhaps = await PerhapsAsync(all, due, past, today, ct);
        var owners = (await db.Accounts.AsNoTracking().Include(a => a.Shares).ToListAsync(ct)).ToDictionary(a => a.Id, a => (IReadOnlyList<Guid>)[.. a.Shares.Select(s => s.PersonId)]);
        return
        [
            .. due.Select(o => new ComingBill(o.Item.Id, o.Occurrence.Due, o.Item.Name, Math.Abs(o.Occurrence.PlannedCents), o.Item.AmountOn(o.Occurrence.Due).Varies, o.Item.Frequency,
                past.Last.GetValueOrDefault(o.Item.Id), false, o.Item.RemindDays, o.Item.TimeZone, owners[o.Item.AccountId], perhaps.GetValueOrDefault((o.Item.Id, o.Occurrence.Due)))),
            .. found.Select(f => f.Suggestion).Select(s => new ComingBill(s.Evidence[^1].Id, s.NextDue, BillWords.NameOf(s.Text), Math.Abs(s.AmountCents), s.Varies, s.Frequency,
                new(s.Evidence[^1].Id, s.Evidence[^1].Date, s.Evidence[^1].AmountCents), true, null, null, owners[s.AccountId])),
        ];
    }

    /// <summary>What may have paid some of the dates already, too early or with too different an amount to be marked as that.</summary>
    /// <param name="all">What is due from so far back that whatever a payment of these weeks was for is in it.</param>
    private async Task<IReadOnlyDictionary<(Guid ItemId, DateOnly Due), LastPayment>> PerhapsAsync(
        IReadOnlyList<ItemOccurrence> all, List<ItemOccurrence> due, PastPayments past, DateOnly today, CancellationToken ct)
    {
        var settled = all.Where(o => !o.Occurrence.IsOwing && o.Occurrence.State != OccurrenceState.Missed).ToLookup(o => o.Item.Id, o => o.Occurrence.Due);
        var dates = all.ToLookup(o => o.Item.Id, o => o.Occurrence.Due);
        var owing = due.ConvertAll(o =>
        {
            var before = dates[o.Item.Id].Where(d => d < o.Occurrence.Due).Select(d => (DateOnly?)d).Max();
            return new OwingDue(RecurringOccurrences.ToDue(o.Item, o.Occurrence.Due),
                EarlyPayments.Since(o.Item.Frequency, o.Occurrence.Due, before is { } day && settled[o.Item.Id].Contains(day), occurrences.Match), past.Last.GetValueOrDefault(o.Item.Id));
        });
        if (owing.Count == 0) return new Dictionary<(Guid, DateOnly), LastPayment>();
        var (accounts, since) = (owing.Select(o => o.Due.AccountId).Distinct().ToList(), owing.Min(o => o.Since));
        // What pays another date, or was chosen for one, is nobody's to ask about.
        var spoken = (await db.RecurringExceptions.Where(x => x.TransactionId != null).Select(x => x.TransactionId!.Value).ToListAsync(ct)).ToHashSet();
        foreach (var paid in all.Select(o => o.Occurrence.Ahead ?? o.Occurrence)) spoken.UnionWith(new[] { paid.TransactionId, paid.Other?.Id }.OfType<Guid>());
        var payments = await db.Transactions.WithoutStraightThrough(db).Where(t => accounts.Contains(t.AccountId) && t.AmountCents < 0 && t.Date >= since && t.Date <= today)
            .Select(t => new Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, null, null, false)).ToListAsync(ct);
        return EarlyPayments.Find(owing, payments.FindAll(p => !spoken.Contains(p.Id)));
    }
}
