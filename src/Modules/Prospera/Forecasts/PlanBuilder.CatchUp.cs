using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Accounts;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;
using CardTerms = Prospera.Forecasting.CardTerms;
using Indexation = Prospera.Forecasting.Indexation;
using LoanTerms = Prospera.Forecasting.LoanTerms;
using SavingsTerms = Prospera.Forecasting.SavingsTerms;

namespace Prospera.Server.Forecasts;

public sealed partial class PlanBuilder
{
    /// <summary>
    /// How far back a payment that nobody has shown is taken to have been made when the records are old. Older ones lack too much
    /// for the recurring items to stand for it.
    /// </summary>
    private const int CatchUpDays = 35;
    /// <summary>How far back a payment that one of its accounts has shown is put on the other: a year.</summary>
    private const int ShownDays = 372;

    /// <summary>What the opening balances have in them, account by account.</summary>
    /// <param name="Of">For the accounts whose balance comes from transactions.</param>
    /// <param name="ValuedOn">For those that go by recorded values, the day of the one used. An account that goes by what it holds is in neither: every entry up to the day before
    /// the start is in its balance, however old the prices are.</param>
    private sealed record Records(DateOnly Start, IReadOnlyDictionary<Guid, AccountRecords> Of, IReadOnlyDictionary<Guid, DateOnly> ValuedOn, Dictionary<Guid, AccountEntity> Open, PaymentMatch Match)
    {
        /// <summary>The last day an account's opening balance has in it.</summary>
        public DateOnly Through(Guid account)
        {
            var before = Start.AddDays(-1);
            if (!Of.TryGetValue(account, out var record)) return ValuedOn.GetValueOrDefault(account, before);
            return record.Latest is { } latest ? latest < before ? latest : before : Open[account].OpeningDate.AddDays(-1);
        }

        /// <summary>
        /// Whether an account's opening balance lacks what moved on a day and it doesn't show. When its records go further, that
        /// may still be on its way for as long as something can be late; after that it is null, for nobody can say.
        /// </summary>
        public bool? Lacks(Guid account, DateOnly moved)
        {
            if (!Of.ContainsKey(account)) return Through(account) < moved;
            if (Open[account].OpeningDate > moved) return false;
            return Through(account) < moved || Start.DayNumber - moved.DayNumber <= Match.LateDays ? true : null;
        }

        /// <summary>Far enough back for every payment that an account may lack.</summary>
        public DateOnly DueFrom(IEnumerable<RecurringItemEntity> items)
        {
            var (far, near) = (Start.AddDays(-ShownDays), Start.AddDays(-CatchUpDays));
            var oldest = items.Where(i => i.Kind == RecurringKind.Transfer).SelectMany(i => new[] { i.AccountId, i.OtherAccountId!.Value }).Where(Open.ContainsKey)
                .Select(a => Through(a).AddDays(-Match.DaysAfter)).Append(near).Min();
            return oldest < far ? far : oldest;
        }
    }

    private async Task<Records> RecordsAsync(Dictionary<Guid, AccountEntity> open, IReadOnlyDictionary<Guid, AccountBalance> opening, DateOnly start, CancellationToken ct) =>
        new(start, await db.AccountRecordsAsync([.. open.Keys], start, RecordDays.Of(home), ct), opening.Where(b => b.Value is { ValueDate: not null, FromHoldings: false }).ToDictionary(b => b.Key, b => b.Value.ValueDate!.Value), open, occurrences.Match);

    /// <param name="Flows">What the opening balances lack, all on the first day.</param>
    /// <param name="Known">For each account with terms for interest or repayments, how far its balance goes.</param>
    private sealed record CaughtUp(IReadOnlyList<Flow> Flows, IReadOnlyDictionary<Guid, Known> Known);

    /// <summary>
    /// The one place that joins what the records show to the first day. Every payment due before the start is in the opening
    /// balances, on the first day, or named as left out, and only one of those, for each account it moves money in:
    /// one that the account showed before the start is in its balance; one that was shown anywhere else, or on the first day
    /// itself, goes on the first day; one that nobody has shown is late, or taken to have been made when the records are old.
    /// Nothing here counts for tax, whose estimate for the time before the start goes by the schedules.
    /// </summary>
    private async Task<CaughtUp> CatchUpAsync(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<ItemOccurrence> due, IReadOnlyDictionary<Guid, PayDetailEntity> pays,
        Records records, IReadOnlyList<PlanAccount> accounts, HashSet<Guid> byTerms, List<Gap> gaps, CancellationToken ct)
    {
        var (start, open) = (records.Start, records.Open);
        var cards = accounts.Where(a => a.Terms is CardTerms).ToDictionary(a => a.Id, a => Math.Max(0, -a.OpeningCents));
        var ours = items.Select(i => i.Id).ToHashSet();
        var (flows, madeUp, leftOut) = (new List<Flow>(), new HashSet<Guid>(), new List<(RecurringItemEntity Item, DateOnly Due, long Cents, bool Moved)>());
        // What an account lacks, from its own side, by the day it moved or was due.
        var lacks = new List<(Guid Account, DateOnly On, long Cents, bool Late, bool Besides)>();
        foreach (var (item, occurrence) in due.Where(d => ours.Contains(d.Item.Id)))
        {
            if (occurrence.State == OccurrenceState.Paid) Shown(item, occurrence);
            else if (occurrence.State != OccurrenceState.Skipped && occurrence.Due < start && occurrence.Due.DayNumber >= start.DayNumber - CatchUpDays) NotShown(item, occurrence);
        }

        var matched = due.SelectMany(d => new[] { d.Occurrence.TransactionId, d.Occurrence.Other?.Id }).OfType<Guid>().ToHashSet();
        // A transfer that is paid besides a loan's own repayment never settles that one early.
        var besides = due.Where(d => Besides(d.Item)).SelectMany(d => new[] { d.Occurrence.TransactionId, d.Occurrence.Other?.Id }).OfType<Guid>().ToHashSet();
        await RecordedAsync();
        foreach (var missed in leftOut.GroupBy(m => (m.Item, m.Moved)))
        {
            var (last, name) = (missed.MaxBy(m => m.Due), missed.Key.Item.Name);
            var amount = Web.MoneyText.Format(Math.Abs(last.Cents));
            gaps.Add(new(ForecastGapKind.DueLeftOut, name, (missed.Key.Moved
                    ? $"{amount} left on {Date(last.Due)} and hasn't reached the other account, so it isn't counted there."
                    : $"{amount} was due on {Date(last.Due)} and isn't in your transactions, so it isn't counted.")
                + (missed.Count() > 1 ? $" Neither are {missed.Count() - 1} before it." : "") + " If it was paid, choose the transaction that paid it; otherwise skip it.", missed.Key.Item.AccountId, missed.Key.Item.Id));
        }

        foreach (var (id, record) in records.Of.Where(r => r.Value is { IsOld: true, Latest: not null }).OrderBy(r => r.Value.Latest).ThenBy(r => r.Key))
        {
            var latest = record.Latest!.Value;
            gaps.Add(new(ForecastGapKind.OldRecords, open[id].Name,
                $"Its latest transaction is from {Date(latest)}. " + (!madeUp.Contains(id) ? "What has happened since then isn't in its balance. "
                    : latest.DayNumber >= start.DayNumber - CatchUpDays ? "The regular bills, pays and transfers due since then are counted as if they were on time, but nothing else that was spent is. "
                    : $"The regular bills, pays and transfers due since {Date(start.AddDays(-CatchUpDays))} are counted as if they were on time, but nothing before that is, nor anything else that was spent. ")
                + "Import a newer file.", id));
        }

        return new(flows, await KnownAsync(items, accounts, records, lacks, matched, besides, gaps, ct));

        bool Besides(RecurringItemEntity item) => item.Kind == RecurringKind.Transfer && !byTerms.Contains(item.Id);

        // At least one account has shown it, so it is known when it moved and what it came to.
        void Shown(RecurringItemEntity item, DueOccurrence paid)
        {
            var (here, there) = (paid.InAccountOn, paid.InOtherOn);
            if (paid.Due >= start && !(here < start || there < start)) return;   // the run pays it on its date
            var cents = paid.ActualCents ?? paid.PlannedCents;
            var moved = here is { } h && there is { } t ? h < t ? h : t : here ?? there!.Value;
            var own = Goes(item.AccountId, here);
            var other = item.OtherAccountId is { } to && Goes(to, there);
            if (own && other) Move(item, cents);
            else if (own) Post(item.Id, item.Name, item.AccountId, cents);
            else if (other) Post(item.Id, item.Name, item.OtherAccountId!.Value, -cents);
            if (own) lacks.Add((item.AccountId, moved, cents, false, Besides(item)));
            if (other) lacks.Add((item.OtherAccountId!.Value, moved, -cents, false, Besides(item)));

            bool Goes(Guid account, DateOnly? shown)
            {
                if (shown is { } day) return day >= start;
                var isLacking = records.Lacks(account, moved);
                if (isLacking is null) leftOut.Add((item, moved, cents, true));
                return isLacking == true;
            }
        }

        void NotShown(RecurringItemEntity item, DueOccurrence unpaid)
        {
            var ends = item.OtherAccountId is { } end ? new[] { item.AccountId, end } : [item.AccountId];
            var kept = ends.Where(records.Of.ContainsKey).ToList();
            // A balance that was typed in, and has never had a transaction, is taken to have everything in it.
            if (kept.All(a => records.Of[a].Latest is null) || kept.Any(a => open[a].OpeningDate > unpaid.Due)) return;
            var unseen = kept.All(a => records.Of[a] is { IsOld: true, Latest: { } latest } && latest < unpaid.Due);
            var planned = pays.GetValueOrDefault(item.Id)?.NetPerPayCents ?? unpaid.PlannedCents;
            var into = item.Kind != RecurringKind.Transfer ? (Guid?)null : planned < 0 ? item.OtherAccountId : item.AccountId;
            if (!unseen && unpaid.State == OccurrenceState.Missed)
            {
                // What a card is owed stays owed, and its own terms pay it.
                if (into is not { } card || !cards.ContainsKey(card)) leftOut.Add((item, unpaid.Due, planned, false));
                return;
            }

            if (!unseen && item.Kind == RecurringKind.Income)
            {
                gaps.Add(new(ForecastGapKind.LateIncome, item.Name, $"{Web.MoneyText.Format(unpaid.PlannedCents)} was due on {Date(unpaid.Due)} and hasn't arrived, so it isn't counted. It will be once its transaction is here.", item.AccountId, item.Id));
                return;
            }

            if (into is { } paidOff && cards.TryGetValue(paidOff, out var owed))
            {
                planned = Math.Sign(planned) * Math.Min(Math.Abs(planned), owed);
                cards[paidOff] = owed - Math.Abs(planned);
                if (planned == 0) return;
            }

            Move(item, planned);
            lacks.Add((item.AccountId, unpaid.Due, planned, !unseen, Besides(item)));
            if (item.OtherAccountId is { } far) lacks.Add((far, unpaid.Due, -planned, !unseen, Besides(item)));
            if (unseen) madeUp.UnionWith(kept);
            else gaps.Add(new(ForecastGapKind.LatePaidFirst, item.Name, $"{Web.MoneyText.Format(Math.Abs(planned))} was due on {Date(unpaid.Due)} and isn't in your transactions yet, so it is paid on the first day.", item.AccountId, item.Id));
        }

        // What was sent to an account that goes by recorded values, since its latest one, without a recurring item.
        async Task RecordedAsync()
        {
            var from = start.AddDays(-ShownDays);
            var valued = records.ValuedOn.Keys.Where(open.ContainsKey).ToList();
            var sent = await db.Transactions.AsNoTracking().Where(t => t.Date < start && t.Date >= from && t.TransferAccountId != null && valued.Contains(t.TransferAccountId.Value))
                .OrderBy(t => t.Date).ThenBy(t => t.Id).Select(t => new { t.Id, t.AccountId, t.Date, t.AmountCents, To = t.TransferAccountId!.Value }).ToListAsync(ct);
            foreach (var one in sent.Where(t => !matched.Contains(t.Id) && records.Lacks(t.To, t.Date) == true))
            {
                Post(one.Id, open.TryGetValue(one.AccountId, out var there) ? $"Transfer with {there.Name}" : "Transfer", one.To, -one.AmountCents);
                lacks.Add((one.To, one.Date, -one.AmountCents, false, false));
            }
        }

        // From the item's account's side.
        void Move(RecurringItemEntity item, long cents)
        {
            if (item.OtherAccountId is not { } other) Post(item.Id, item.Name, item.AccountId, cents);
            else flows.Add(OnFirstDay(item.Id, item.Name, FlowKind.Transfer, cents < 0 ? item.AccountId : other, cents < 0 ? other : item.AccountId, cents));
        }

        void Post(Guid id, string name, Guid account, long cents) => flows.Add(OnFirstDay(id, name, cents < 0 ? FlowKind.Bill : FlowKind.Income, account, null, cents));

        Flow OnFirstDay(Guid id, string name, FlowKind kind, Guid account, Guid? to, long cents) =>
            new(id, name, kind, account, to, Math.Abs(cents), new(Forecasting.Frequency.Once, start), Indexation.None, CaughtUp: true);
    }

    /// <summary>
    /// How far the balance of each loan, card and savings account with terms goes, and what it was each night since the last
    /// interest it has, so that the run makes up the interest it lacks and doesn't repay again what was repaid early.
    /// </summary>
    private async Task<Dictionary<Guid, Known>> KnownAsync(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<PlanAccount> accounts, Records records,
        IReadOnlyList<(Guid Account, DateOnly On, long Cents, bool Late, bool Besides)> lacks, HashSet<Guid> matched, HashSet<Guid> besides, List<Gap> gaps, CancellationToken ct)
    {
        var (start, before) = (records.Start, records.Start.AddDays(-1));
        var known = new Dictionary<Guid, Known>();
        var bearing = accounts.Where(a => a.Terms is LoanTerms or CardTerms or SavingsTerms).ToList();
        var (ids, loans) = (bearing.Select(a => a.Id).ToList(), bearing.Where(a => a.Terms is LoanTerms).Select(a => a.Id).ToList());
        // No night before the last interest that any of them has matters.
        var from = bearing.Select(a => records.Through(a.Id)).Append(start.AddDays(-CatchUpDays)).Min().AddDays(-31);
        if (from < start.AddDays(-ShownDays)) from = start.AddDays(-ShownDays);
        var rows = db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date >= from && t.Date < start);
        var has = (await rows.GroupBy(t => new { t.AccountId, t.Date }).Select(g => new { g.Key.AccountId, g.Key.Date, Cents = g.Sum(t => t.AmountCents) }).ToListAsync(ct))
            .ToLookup(t => t.AccountId, t => new Moved(t.Date, t.Cents));
        // Money back on a card isn't a payment, unless it is a transfer or what a recurring one is due to be.
        var paid = (await rows.Where(t => t.AmountCents > 0 && !besides.Contains(t.Id) && (loans.Contains(t.AccountId) || t.TransferId != null || t.TransferAccountId != null || matched.Contains(t.Id)))
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.AccountId, t => new Moved(t.Date, t.AmountCents));
        foreach (var account in bearing)
        {
            var came = lacks.Where(a => a.Account == account.Id && a.On < start).ToList();
            var isPaid = came.Any(a => a.Cents > 0);
            var isItem = items.Any(i => i.Kind == RecurringKind.Transfer && (i.AccountId == account.Id || i.OtherAccountId == account.Id));
            var typed = records.Of.TryGetValue(account.Id, out var record) && record.Latest is null;
            var (through, next) = (records.Through(account.Id), (DateOnly?)null);
            switch (account.Terms)
            {
                case LoanTerms loan:
                    if (LastDay(loan.ChargeDay) > through && !isPaid && (typed || !isItem))
                    {
                        if (!typed) NotShown("so neither that nor the interest since is counted");
                        through = before;
                    }

                    next = loan.Repayments.NextAfter(before);
                    break;
                case CardTerms card:
                    // What was bought on it is owed whether or not anyone knows what was paid, and so is its interest.
                    if (!card.PaidInFull && LastDay(card.DueDay) > through && !isPaid && !isItem && !typed) NotShown("so that isn't counted, though the interest since is");
                    next = DateIn(start, card.DueDay) is var soon && soon >= start ? soon : DateIn(start.AddMonths(1), card.DueDay);
                    break;
            }

            // A balance that was typed in has everything in it, unless something shows that it doesn't.
            if (typed && came.Count == 0) through = before;
            var repayments = account.Terms is LoanTerms { Repayments: var own } ? own : new Schedule(Forecasting.Frequency.Monthly, start);
            var early = next is not { } due ? [] : Early([.. paid[account.Id].Concat(came.Where(a => a.Cents > 0 && !a.Besides).Select(a => new Moved(a.On, a.Cents)))],
                (repayments with { First = due, Last = null, Starting = null }).BackTo(start.AddDays(-ShownDays)).Select(d => (DateOnly?)d).FirstOrDefault(), due, records.Match.LoanDaysBefore);
            // One that is late was still owed until the start.
            known.Add(account.Id, new(through, [.. has[account.Id]], [.. came.Where(a => !a.Late).Select(a => new Moved(a.On, a.Cents))], records.Match.AmountPercent, early));

            void NotShown(string then) => gaps.Add(new(ForecastGapKind.DueLeftOut, account.Name,
                $"What is owed is from {Date(through)}, and nothing shows what has been repaid since, {then}. Import a newer file, or add its repayment as a recurring transfer.", account.Id));
        }

        return known;

        // The latest one before the start.
        DateOnly LastDay(int day) => DateIn(before, day) is var inMonth && inMonth <= before ? inMonth : DateIn(before.AddMonths(-1), day);

        static DateOnly DateIn(DateOnly month, int day) => new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
    }

    /// <summary>
    /// What of these repayments was for the next due date: as early as a loan repayment may be, and nearer to it than to the one before, unless that
    /// one has another as near and not much smaller.
    /// </summary>
    private static List<Moved> Early(IReadOnlyList<Moved> repaid, DateOnly? last, DateOnly next, int earliest)
    {
        return [.. repaid.Index().Where(r => next > r.Item.On && next.DayNumber - r.Item.On.DayNumber <= earliest && IsForNext(r.Index, r.Item)).Select(r => r.Item with { On = next })];

        bool IsForNext(int index, Moved one)
        {
            if (last is not { } day || Days(one, day) > Days(one, next)) return true;
            return repaid.Index().Any(o => o.Index != index && Days(o.Item, day) <= Days(one, day) && 2 * o.Item.Cents >= one.Cents);
        }

        static int Days(Moved one, DateOnly day) => Math.Abs(one.On.DayNumber - day.DayNumber);
    }

    /// <summary>
    /// The interest and dividends since 1 July that the transactions show, by category or by what the bank called them, for the
    /// first year's tax. An account that earns some and shows none is named.
    /// </summary>
    private async Task<List<EarnedBefore>> EarnedAsync(IReadOnlyList<PlanAccount> accounts, Dictionary<Guid, AccountEntity> open, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var july = new DateOnly(start.Month >= 7 ? start.Year : start.Year - 1, 7, 1);
        var cash = accounts.Where(a => open[a.Id].Kind.HoldsCash()).Select(a => a.Id).ToList();
        if (start == july) return [];

        var rows = await (from l in CategoryLines.Query(db, db.Transactions.AsNoTracking().Where(t => cash.Contains(t.AccountId) && t.Date >= july && t.Date < start && t.TransferId == null && t.TransferAccountId == null))
                          join t in db.Transactions on l.TransactionId equals t.Id
                          join c in db.Categories on l.CategoryId equals c.Id into sorted
                          from c in sorted.DefaultIfEmpty()
                          where l.AmountCents > 0 && (c == null || c.Kind == CategoryKind.Income)
                          select new { l.AccountId, l.AmountCents, t.MatchText, Category = c!.Name }).ToListAsync(ct);
        var earned = new List<EarnedBefore>();
        foreach (var row in rows)
        {
            bool Says(params string[] words) => words.Any(w => row.Category is null ? row.MatchText.Contains(w, StringComparison.OrdinalIgnoreCase) : row.Category.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (Says("Interest")) earned.Add(new(row.AccountId, false, row.AmountCents));
            else if (Says("Dividend", "Distribution"))
            {
                // Its owners are taxed, who may not be the owners of the account it is paid to.
                var shares = accounts.Where(a => a.Type == AccountType.Shares).ToList();
                var from = shares.FirstOrDefault(a => a.Terms is Forecasting.GrowthTerms g && g.IncomePaidTo == row.AccountId) ?? (shares.Count == 1 ? shares[0] : null);
                earned.Add(new(from?.Id ?? row.AccountId, true, row.AmountCents));
            }
        }

        foreach (var account in accounts)
        {
            var dividends = account.Terms is Forecasting.GrowthTerms { IncomeYieldBp: > 0 };
            var interest = account is { OpeningCents: > 0, Terms: SavingsTerms savings } && (savings.BonusBp > 0 || savings.BaseRates.Any(r => r.RateBp > 0));
            if ((!dividends && !interest) || earned.Any(e => e.Account == account.Id && e.Dividends == dividends)) continue;
            gaps.Add(new(ForecastGapKind.EarnedBeforeLeftOut, account.Name,
                $"No {(dividends ? "dividends" : "interest")} from it since 1 July can be told from your transactions, so none is in this year's tax, which may be a little low. Give what it paid the category {(dividends ? "Dividends" : "Interest")}.", account.Id));
        }

        return [.. earned.GroupBy(e => (e.Account, e.Dividends)).Select(g => new EarnedBefore(g.Key.Account, g.Key.Dividends, g.Sum(e => e.Cents)))];
    }

    private static string Date(DateOnly day) => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
