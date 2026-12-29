using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Forecasts;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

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
        // One entered for a day that hasn't come yet isn't last time.
        var last = payments.Where(o => o.Item.Kind != RecurringKind.Transfer && o.Occurrence.PaidOn <= today).GroupBy(o => o.Item.Id).ToDictionary(g => g.Key, g =>
        {
            var latest = g.MaxBy(o => o.Occurrence.PaidOn)!.Occurrence;
            return new LastPayment(latest.TransactionId!.Value, latest.PaidOn!.Value, latest.ActualCents!.Value);
        });
        foreach (var item in items.Where(i => i.Kind != RecurringKind.Transfer && !last.ContainsKey(i.Id)))
        {
            if (await BeforeFirstAsync(item, ct) is { } earlier) last[item.Id] = earlier;
        }

        return new(await PaidAsync(payments, ct), last);
    }

    /// <summary>
    /// What seems to have paid an item on the date before its first: one just added from what was found, or typed in when the next one was near, has only that to go by. Whatever the amount,
    /// but one like it goes first, as two bills can have the same words.
    /// </summary>
    private async Task<LastPayment?> BeforeFirstAsync(RecurringItemEntity item, CancellationToken ct)
    {
        if (item.FirstDue.Year < 3) return null;
        var schedule = item.Schedule;
        var before = schedule.BackTo(item.FirstDue.AddMonths(-13)).First();
        var near = Math.Min(MostDaysNear, 365 / schedule.PerYear / 4);
        var (from, to, planned) = (before.AddDays(-near), before.AddDays(near), item.AmountOn(item.FirstDue).AmountCents);
        var (moneyOut, text, account, today) = (planned < 0, item.MatchText, item.AccountId, clock.Today());
        var found = await db.Transactions.Where(t => t.AccountId == account && t.Date >= from && t.Date <= to && t.Date <= today && t.AmountCents < 0 == moneyOut && t.MatchText.Contains(text))
            .Select(t => new LastPayment(t.Id, t.Date, t.AmountCents)).ToListAsync(ct);
        return found.OrderBy(t => Math.Abs(t.Cents - planned) * 2 > Math.Abs(planned)).ThenBy(t => Math.Abs(t.On.DayNumber - before.DayNumber)).ThenBy(t => Math.Abs(t.Cents - planned)).ThenBy(t => t.TransactionId)
            .FirstOrDefault();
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
    private Task<List<Candidate>> CandidatesAsync(DateOnly first, DateOnly last, PaymentMatch match, CancellationToken ct)
    {
        var (start, end) = (Shift(first, -match.EarliestDays), Shift(last, match.DaysAfter));
        return (from t in db.Transactions
                // Never null on this side, so that PostgreSQL can look the pair up instead of trying every transaction with every transfer.
                from pair in db.Transactions.Where(p => p.TransferId != null && p.TransferId == (t.TransferId ?? Guid.Empty) && p.Id != t.Id).DefaultIfEmpty()
                where (t.Date >= start && t.Date <= end
                        && db.RecurringItems.Any(i => (i.AccountId == t.AccountId && i.Amounts.Any(a => a.AmountCents < 0 == t.AmountCents < 0)
                                && (t.MatchText.Contains(i.MatchText) || (i.OtherAccountId != null && t.CategoryId == null && !t.IsSplit)))
                            || (i.OtherAccountId == t.AccountId && i.Amounts.Any(a => a.AmountCents < 0 != t.AmountCents < 0)
                                && (t.MatchText.Contains(i.MatchText) || (t.CategoryId == null && !t.IsSplit)))))
                    || db.RecurringExceptions.Any(x => x.TransactionId != null && (x.TransactionId == t.Id || x.TransactionId == pair.Id))
                select new Candidate(
                    t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.TransferAccountId ?? (Guid?)pair.AccountId, (Guid?)pair.Id, t.CategoryId != null || t.IsSplit)).ToListAsync(ct);
    }

    private static DateOnly Shift(DateOnly day, int days) => DateOnly.FromDayNumber(Math.Clamp(day.DayNumber + days, 0, DateOnly.MaxValue.DayNumber));
}
