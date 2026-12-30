using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Recurring;

/// <summary>An occurrence with the item it is of, whose accounts are loaded.</summary>
public sealed record ItemOccurrence(RecurringItemEntity Item, DueOccurrence Occurrence);

/// <summary>When a bill or an income was last paid, and what it came to from its account's side.</summary>
public sealed record LastPayment(Guid TransactionId, DateOnly On, long Cents);

/// <param name="Paid">The items something has paid.</param>
/// <param name="Last">The latest payment of each, before its first date too; none for a transfer.</param>
public sealed record PastPayments(IReadOnlySet<Guid> Paid, IReadOnlyDictionary<Guid, LastPayment> Last);

/// <summary>What is due in a period and what became of it, from the stored items, transactions and corrections.</summary>
public sealed class RecurringOccurrences(ProsperaDbContext db, HouseholdClock clock, HomeChoices home)
{
    /// <summary>What a payment must be like to pay something, as the home has it now.</summary>
    public PaymentMatch Match => PaymentMatch.Of(home);

    /// <summary>Every item, with its accounts.</summary>
    public Task<List<RecurringItemEntity>> ItemsAsync(CancellationToken ct) =>
        db.RecurringItems.AsNoTracking().Include(i => i.Account).Include(i => i.OtherAccount).ToListAsync(ct);

    /// <summary>
    /// The occurrences due in a period, by date then item name. Every item takes part in the matching, because two may be
    /// after the same transaction, so ask for all and leave out what isn't wanted.
    /// </summary>
    /// <param name="by">What a payment must be like; null for what the home chose.</param>
    public async Task<IReadOnlyList<ItemOccurrence>> BetweenAsync(DateOnly from, DateOnly to, CancellationToken ct, PaymentMatch? by = null)
    {
        var items = (await ItemsAsync(ct)).ToDictionary(i => i.Id);
        var match = by ?? Match;
        var (first, last) = (Shift(from, -match.Margin), Shift(to, match.Margin));
        var dues = items.Values.SelectMany(i => i.Schedule.Between(first, last).Select(due => ToDue(i, due))).ToList();
        if (dues.Count == 0) return [];

        var scheduled = dues.Select(d => (d.ItemId, d.Due)).ToHashSet();
        var corrections = await db.RecurringExceptions.AsNoTracking().ToListAsync(ct);
        // One for a date outside the period still keeps its transaction from paying anything else.
        var exceptions = corrections.Where(c => scheduled.Contains((c.ItemId, c.Due)) || items[c.ItemId].Schedule.CountBetween(c.Due, c.Due) > 0)
            .Select(c => new OccurrenceException(c.ItemId, c.Due, c.Kind, c.TransactionId)).ToList();
        var occurrences = OccurrenceMatcher.Match(dues, await CandidatesAsync(first, last, match, ct), exceptions, clock.Today(), match);
        return [.. occurrences.Where(o => o.Due >= from && o.Due <= to).Select(o => new ItemOccurrence(items[o.ItemId], o))
            .OrderBy(o => o.Occurrence.Due).ThenBy(o => o.Item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Item.Id)];
    }

    public static ItemDue ToDue(RecurringItemEntity item, DateOnly due)
    {
        var amount = item.AmountOn(due);
        var into = item.Kind != RecurringKind.Transfer ? null : amount.AmountCents < 0 ? item.OtherAccount : item.Account;
        return new(item.Id, due, amount.AmountCents, amount.Varies, item.AccountId, item.MatchText, item.OtherAccountId,
            ToLoan: into?.Kind.Terms() == TermsKind.Loan);
    }

    /// <summary>One for each amount the item has had or will have, for telling its transactions whatever their dates.</summary>
    public static IReadOnlyList<ItemDue> ToDues(RecurringItemEntity item) => [.. item.Amounts.Select(a => ToDue(item, a.From))];

    /// <summary>
    /// The same with what is entered already for a date the household hasn't reached, as if it had. For what is said and kept about the
    /// transactions themselves, such as which are linked, and never for a figure.
    /// </summary>
    public async Task<IReadOnlyList<ItemOccurrence>> EnteredBetweenAsync(DateOnly from, DateOnly to, CancellationToken ct, PaymentMatch? by = null) =>
        [.. (await BetweenAsync(from, to, ct, by)).Select(o => o with { Occurrence = o.Occurrence.Ahead ?? o.Occurrence })];

    /// <summary>The items something has paid, of those first due on a date or later. What is due in the next days may have been paid already.</summary>
    public async Task<IReadOnlySet<Guid>> PaidAsync(DateOnly firstDue, CancellationToken ct) => await PaidAsync(await PaymentsAsync(firstDue, LatestPaid, ct), ct);

    /// <summary>The same, from the payments found already.</summary>
    private async Task<IReadOnlySet<Guid>> PaidAsync(IReadOnlyList<ItemOccurrence> payments, CancellationToken ct)
    {
        // A transaction chosen by hand may be for any date.
        var paid = (await db.RecurringExceptions.Where(x => x.Kind == ExceptionKind.PaidBy).Select(x => x.ItemId).ToListAsync(ct)).ToHashSet();
        paid.UnionWith(payments.Select(o => o.Item.Id));
        return paid;
    }

    private async Task<IReadOnlyList<ItemOccurrence>> PaymentsAsync(DateOnly firstDue, DateOnly until, CancellationToken ct) =>
        firstDue > until ? [] : [.. (await EnteredBetweenAsync(firstDue, until, ct)).Where(o => o.Occurrence.State == OccurrenceState.Paid)];

    /// <summary>The latest date that can have been paid already without anyone saying by what.</summary>
    private DateOnly LatestPaid => clock.Today().AddDays(Match.EarliestDays);

    /// <summary>What was paid of some items, whose accounts are loaded: which have been at all, and the latest payment of each.</summary>
    public async Task<PastPayments> PastAsync(IReadOnlyList<RecurringItemEntity> items, CancellationToken ct)
    {
        if (items.Count == 0) return new(new HashSet<Guid>(), new Dictionary<Guid, LastPayment>());
        // A payment chosen by hand may be for a date further ahead, such as a yearly bill's paid a month early.
        var (today, until) = (clock.Today(), LatestPaid);
        if (await db.RecurringExceptions.Where(x => x.Kind == ExceptionKind.PaidBy).MaxAsync(x => (DateOnly?)x.Due, ct) is { } byHand && byHand > until) until = byHand;
        var payments = await PaymentsAsync(items.Min(i => i.FirstDue), until, ct);
        var last = LastPayments(payments, today);
        foreach (var (item, earlier) in await BeforeFirstAsync([.. items.Where(i => i.Kind != RecurringKind.Transfer && !last.ContainsKey(i.Id) && i.FirstDue.Year >= 3)], today, ct)) last[item] = earlier;
        return new(await PaidAsync(payments, ct), last);
    }

    /// <summary>
    /// The latest payment of each item. None for a transfer. One that was only recognised, and is nowhere near what was planned, is likely another bill's: it isn't last time, whatever it paid.
    /// </summary>
    /// <param name="today">One entered for a day that hasn't come yet isn't last time.</param>
    internal static Dictionary<Guid, LastPayment> LastPayments(IReadOnlyList<ItemOccurrence> payments, DateOnly today) =>
        payments.Where(o => o.Item.Kind != RecurringKind.Transfer && !(o.Occurrence.PaidOn > today) && (o.Occurrence.Corrected || PaymentMatch.IsAbout(o.Occurrence.ActualCents!.Value, o.Occurrence.PlannedCents)))
            .GroupBy(o => o.Item.Id).ToDictionary(g => g.Key, g =>
        {
            var latest = g.MaxBy(o => o.Occurrence.PaidOn)!.Occurrence;
            return new LastPayment(latest.TransactionId!.Value, latest.PaidOn!.Value, latest.ActualCents!.Value);
        });

    /// <summary>
    /// What seems to have paid each of some items on the date before its first: one just added from what was found, or typed in when the next one was near, has only that to go by. All are looked up
    /// at once. An item without any isn't in the answer.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, LastPayment>> BeforeFirstAsync(IReadOnlyList<RecurringItemEntity> items, DateOnly today, CancellationToken ct)
    {
        if (items.Count == 0) return new Dictionary<Guid, LastPayment>();
        var wanted = items.Select(item =>
        {
            var schedule = item.Schedule;
            var before = schedule.BackTo(item.FirstDue.AddMonths(-13)).First();
            var near = Math.Min(MostDaysNear, 365 / schedule.PerYear / 4);
            return (Item: item, Before: before, From: before.AddDays(-near), To: before.AddDays(near), Planned: item.AmountOn(item.FirstDue).AmountCents);
        }).ToList();
        var (ids, earliest, latest) = (items.Select(i => i.Id).ToList(), wanted.Min(w => w.From), wanted.Max(w => w.To));
        if (latest > today) latest = today;
        var like = (await (from t in db.Transactions.WithoutStraightThrough(db)
                           join i in db.RecurringItems on t.AccountId equals i.AccountId
                           where ids.Contains(i.Id) && t.Date >= earliest && t.Date <= latest && t.MatchText.Contains(i.MatchText)
                           select new { Item = i.Id, t.Id, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.Item, t => new LastPayment(t.Id, t.Date, t.AmountCents));
        var found = new Dictionary<Guid, LastPayment>();
        foreach (var (item, before, start, end, planned) in wanted)
        {
            var nearest = like[item.Id].Where(t => t.On >= start && t.On <= end && Math.Sign(t.Cents) == Math.Sign(planned) && PaymentMatch.IsAbout(t.Cents, planned))
                .OrderBy(t => Math.Abs(t.On.DayNumber - before.DayNumber)).ThenBy(t => Math.Abs(t.Cents - planned)).ThenBy(t => t.TransactionId).FirstOrDefault();
            if (nearest is not null) found[item.Id] = nearest;
        }

        return found;
    }

    private const int MostDaysNear = 14;

    /// <summary>The dates nobody waits for any more, by item: those paid or skipped, from as far back as something can be late.</summary>
    public async Task<IReadOnlySet<(Guid ItemId, DateOnly Due)>> SettledAsync(CancellationToken ct)
    {
        // What is further ahead can only have been settled by hand.
        var settled = (await db.RecurringExceptions.Select(x => new { x.ItemId, x.Due }).ToListAsync(ct)).Select(x => (x.ItemId, x.Due)).ToHashSet();
        var (today, match) = (clock.Today(), Match);
        settled.UnionWith((await BetweenAsync(today.AddDays(-match.LateDays), today.AddDays(match.EarliestDays), ct))
            .Where(o => o.Occurrence.State is OccurrenceState.Paid or OccurrenceState.Skipped).Select(o => (o.Item.Id, o.Occurrence.Due)));
        return settled;
    }

    /// <summary>The first date an item is still waited for: a late one, otherwise the next one that isn't paid already. Null when there is none.</summary>
    public DateOnly? NextUnpaid(RecurringItemEntity item, IReadOnlySet<(Guid ItemId, DateOnly Due)> settled)
    {
        var schedule = item.Schedule;
        var due = schedule.NextAfter(clock.Today().AddDays(-Match.LateDays - 1));
        while (due is { } day && settled.Contains((item.Id, day))) due = schedule.NextAfter(day);
        return due;
    }

    /// <summary>
    /// The transactions that may pay something due between two dates, and those chosen by hand, whenever they were. At a
    /// transfer's other end that is any that goes the right way and has no category, because its words are the bank's.
    /// </summary>
    private async Task<List<Candidate>> CandidatesAsync(DateOnly first, DateOnly last, PaymentMatch match, CancellationToken ct)
    {
        var (start, end) = (Shift(first, -match.EarliestDays), Shift(last, match.DaysAfter));
        // What went straight through an account paid nothing, unless someone chose it before. A side whose other one an assistant doesn't see went to an account like no other.
        var found = await (from t in db.Transactions
                // Never null on this side, so that PostgreSQL can look the pair up instead of trying every transaction with every transfer.
                from pair in db.Transactions.Where(p => p.TransferId != null && p.TransferId == (t.TransferId ?? Guid.Empty) && p.Id != t.Id).DefaultIfEmpty()
                where (t.Date >= start && t.Date <= end && (t.TransferId == null || pair.AccountId != t.AccountId)
                        && db.RecurringItems.Any(i => (i.AccountId == t.AccountId && i.Amounts.Any(a => a.AmountCents < 0 == t.AmountCents < 0)
                                && (t.MatchText.Contains(i.MatchText) || (i.OtherAccountId != null && t.CategoryId == null && !t.IsSplit)))
                            || (i.OtherAccountId == t.AccountId && i.Amounts.Any(a => a.AmountCents < 0 != t.AmountCents < 0)
                                && (t.MatchText.Contains(i.MatchText) || (t.CategoryId == null && !t.IsSplit)))))
                    || db.RecurringExceptions.Any(x => x.TransactionId != null && (x.TransactionId == t.Id || x.TransactionId == pair.Id))
                select new
                {
                    t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, Other = t.TransferAccountId ?? (Guid?)pair.AccountId, IsLinked = t.TransferId != null, PairId = (Guid?)pair.Id,
                    IsSorted = t.CategoryId != null || t.IsSplit,
                }).ToListAsync(ct);
        return [.. found.Select(t => new Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.Other ?? (t.IsLinked ? Guid.Empty : null), t.PairId, t.IsSorted))];
    }

    private static DateOnly Shift(DateOnly day, int days) => DateOnly.FromDayNumber(Math.Clamp(day.DayNumber + days, 0, DateOnly.MaxValue.DayNumber));
}
