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
    /// How far back a payment that is due and isn't in the records is told of. When the records are old it is taken to have been made, as far back as
    /// the days are filled in (<see cref="MissingDays.Most"/>), or there would be the spending of some weeks without their pays.
    /// </summary>
    private const int CatchUpDays = 35;
    /// <summary>How far back a payment that one of its accounts has shown is put on the other: a year.</summary>
    private const int ShownDays = 372;

    /// <summary>A balance that was recorded or reconciled after an account's latest transaction.</summary>
    /// <param name="On">The last day it has in it, before the start.</param>
    /// <param name="OffCents">What it has that the transactions don't: what moved in between, whatever it was.</param>
    private sealed record BalanceCheck(DateOnly On, long OffCents);

    /// <summary>What the opening balances have in them, account by account.</summary>
    /// <param name="Of">For the accounts whose balance comes from transactions.</param>
    /// <param name="ValuedOn">For those that go by recorded values, the day of the one used. An account that goes by what it holds is in neither: every entry up to the day before
    /// the start is in its balance, however old the prices are.</param>
    /// <param name="Checks">For the accounts that have been silent for longer than is usual.</param>
    private sealed record Records(DateOnly Start, IReadOnlyDictionary<Guid, AccountRecords> Of, IReadOnlyDictionary<Guid, DateOnly> ValuedOn, Dictionary<Guid, AccountEntity> Open, PaymentMatch Match,
        IReadOnlyDictionary<Guid, BalanceCheck> Checks)
    {
        /// <summary>The last day an account's opening balance has in it.</summary>
        public DateOnly Through(Guid account)
        {
            var before = Start.AddDays(-1);
            if (!Of.TryGetValue(account, out var record)) return ValuedOn.GetValueOrDefault(account, before);
            if (Checks.TryGetValue(account, out var check)) return check.On;
            return record.Latest is { } latest ? latest < before ? latest : before : Open[account].OpeningDate.AddDays(-1);
        }

        /// <summary>
        /// Whether an account's opening balance lacks what moved on a day and it doesn't show. When its records go further, that
        /// may still be on its way for as long as something can be late; after that it is null, for nobody can say.
        /// </summary>
        public bool? Lacks(Guid account, DateOnly moved)
        {
            if (!Of.ContainsKey(account)) return Through(account) < moved;
            if (Open[account].OpeningDate > moved || (Of[account].Latest is not null && Has(account, moved))) return false;
            return Through(account) < moved || Start.DayNumber - moved.DayNumber <= Match.LateDays ? true : null;
        }

        /// <summary>
        /// The accounts that still have days missing, with how many. One with nothing for longer than <see cref="MissingDays.Most"/> is here with none: it is
        /// taken to be used no more.
        /// </summary>
        public IReadOnlyDictionary<Guid, int> Old { get; } = Of.Where(r => IsQuiet(r.Value)).Select(r => (r.Key, r.Value, Days: Missing(Start, r.Value.Latest!.Value, Checks.GetValueOrDefault(r.Key))))
            .Where(r => r.Days >= r.Value.QuietDays && r.Days >= r.Value.UsualDays).ToDictionary(r => r.Key, r => r.Days > MissingDays.Most ? 0 : r.Days);

        private static int Missing(DateOnly start, DateOnly latest, BalanceCheck? check) => start.DayNumber - 1 - (check?.On ?? latest).DayNumber;

        /// <summary>The accounts that lack a few days, too few to be old, with how many. Nothing is filled in for them.</summary>
        public IReadOnlyDictionary<Guid, int> Lately { get; } = Of.Where(r => r.Value.Latest is not null && !IsQuiet(r.Value)).Select(r => (r.Key, r.Value.QuietDays, Days: Missing(Start, r.Value.Latest!.Value, Checks.GetValueOrDefault(r.Key))))
            .Where(r => r.Days > 0 && r.Days <= r.QuietDays).ToDictionary(r => r.Key, r => r.Days);

        /// <summary>How far the payments are here, for the accounts that would be old by them. A balance recorded later that agrees says that there were none until then.</summary>
        public IReadOnlyDictionary<Guid, DateOnly> Ends { get; } =
            Of.Where(r => IsQuiet(r.Value)).ToDictionary(r => r.Key, r => Checks.GetValueOrDefault(r.Key) is { OffCents: 0 } check ? check.On : r.Value.Latest!.Value);

        /// <summary>
        /// Those of <see cref="Ends"/> and <see cref="Old"/> that were used often enough to know that something is missing. What was due is filled in on any old account, but what is usual only on these, and only their
        /// averages leave the weeks since out: a card used three times in October has nothing in November, as far as anyone can tell.
        /// </summary>
        public (IReadOnlyDictionary<Guid, DateOnly> Ends, IReadOnlyDictionary<Guid, int> Old) Often => often ??= (Ends.Where(e => Of[e.Key].IsMissingSome).ToDictionary(), Old.Where(e => Of[e.Key].IsMissingSome).ToDictionary());

        private (IReadOnlyDictionary<Guid, DateOnly>, IReadOnlyDictionary<Guid, int>)? often;

        /// <summary>Whether the account has been silent for longer than is usual for it, whatever else is known of its balance.</summary>
        public static bool IsQuiet(AccountRecords record) => record is { IsOld: true, Latest: not null };

        /// <summary>Whether a balance has in it what no transaction shows: one that was typed in, or was recorded on that day or later.</summary>
        public bool Has(Guid account, DateOnly on) => Of[account].Latest is not { } latest || (on > latest && Checks.GetValueOrDefault(account)?.On >= on);

        /// <summary>
        /// For how many days neither of two accounts has what moved between them, and for how many more only the first lacks it. That is so when the other goes
        /// by recorded values, which have had it since. When one's own transactions go further they show what moved, and nothing is filled in.
        /// </summary>
        public (int Both, int First) Unseen(Guid first, Guid other)
        {
            if (!Open.ContainsKey(first)) return (Old.GetValueOrDefault(other), 0);
            if (!Open.ContainsKey(other)) return (Old.GetValueOrDefault(first), 0);
            if ((!Old.ContainsKey(first) && !Old.ContainsKey(other)) || Old.GetValueOrDefault(first, 1) == 0 || Old.GetValueOrDefault(other, 1) == 0) return (0, 0);
            var both = Math.Min(MissingDays.Most, Math.Min(Lag(first), Lag(other)));
            return (both, Of.ContainsKey(other) ? 0 : Math.Max(0, Old.GetValueOrDefault(first) - both));

            // A balance that was typed in, and has never had a transaction, is taken to have everything in it.
            int Lag(Guid account) => Of.TryGetValue(account, out var record) && record.Latest is null ? 0 : Math.Max(0, Start.DayNumber - 1 - Through(account).DayNumber);
        }

        /// <summary>Far enough back for every payment that an account may lack.</summary>
        public DateOnly DueFrom(IEnumerable<RecurringItemEntity> items)
        {
            var (far, near) = (Start.AddDays(-ShownDays), Start.AddDays(-(Ends.Count > 0 ? MissingDays.Most : CatchUpDays)));
            var oldest = items.Where(i => i.Kind == RecurringKind.Transfer).SelectMany(i => new[] { i.AccountId, i.OtherAccountId!.Value }).Where(Open.ContainsKey)
                .Select(a => Through(a).AddDays(-Match.DaysAfter)).Append(near).Min();
            return oldest < far ? far : oldest;
        }
    }

    private async Task<Records> RecordsAsync(Dictionary<Guid, AccountEntity> open, IReadOnlyDictionary<Guid, AccountBalance> opening, DateOnly start, CancellationToken ct)
    {
        var records = await db.AccountRecordsAsync([.. open.Keys], start, RecordDays.Of(home), ct);
        var (checks, quiet) = (new Dictionary<Guid, BalanceCheck>(), records.Where(r => Records.IsQuiet(r.Value)).Select(r => r.Key).ToList());
        if (quiet.Count > 0)
        {
            var values = await db.RecordedValues.AsNoTracking().Where(v => quiet.Contains(v.AccountId) && v.Date <= start && !db.RecordedValues.Any(w => w.AccountId == v.AccountId && w.Date > v.Date && w.Date <= start)).ToListAsync(ct);
            foreach (var value in values.Where(v => v.Date > records[v.AccountId].Latest && opening.ContainsKey(v.AccountId)))
                checks.Add(value.AccountId, new(value.Date < start ? value.Date : start.AddDays(-1), value.AmountCents - opening[value.AccountId].Cents));
        }

        return new(start, records, opening.Where(b => b.Value is { ValueDate: not null, FromHoldings: false }).ToDictionary(b => b.Key, b => b.Value.ValueDate!.Value), open, occurrences.Match, checks);
    }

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
        Records records, IReadOnlyList<PlanAccount> accounts, HashSet<Guid> byTerms, IReadOnlyDictionary<Guid, LoanRepaid> byLoan, List<Gap> gaps, CancellationToken ct)
    {
        var (start, open) = (records.Start, records.Open);
        var cards = accounts.Where(a => a.Terms is CardTerms).ToDictionary(a => a.Id, a => Math.Max(0, -a.OpeningCents - (records.Checks.GetValueOrDefault(a.Id)?.OffCents ?? 0)));
        var ours = items.Select(i => i.Id).ToHashSet();
        var (flows, madeUp, leftOut) = (new List<Flow>(), new Dictionary<Guid, long>(), new List<(RecurringItemEntity Item, DateOnly Due, long Cents, bool Moved)>());
        // What an account lacks, from its own side, by the day it moved or was due.
        var lacks = new List<(Guid Account, DateOnly On, long Cents, bool Late, bool Besides)>();
        foreach (var (account, check) in records.Checks.Where(c => c.Value.OffCents != 0).OrderBy(c => c.Key))
        {
            Post(account, $"Not in your transactions, {open[account].Name}", account, check.OffCents);
            lacks.Add((account, check.On, check.OffCents, false, true));
        }

        var matched = due.SelectMany(d => new[] { d.Occurrence.TransactionId, d.Occurrence.Other?.Id }).OfType<Guid>().ToHashSet();
        var elsewhere = await ElsewhereAsync(items, records, matched, ct);
        var atAnother = await PaidAtAnotherAmountAsync(items, due, matched, start, ct);
        foreach (var (item, occurrence) in due.Where(d => ours.Contains(d.Item.Id)))
        {
            if (occurrence.State == OccurrenceState.Paid) Shown(item, occurrence);
            else if (occurrence.State != OccurrenceState.Skipped && occurrence.Due < start) NotShown(item, occurrence);
        }

        // A transfer that is paid besides a loan's own repayment never settles that one early.
        var besides = due.Where(d => Besides(d.Item)).SelectMany(d => new[] { d.Occurrence.TransactionId, d.Occurrence.Other?.Id }).OfType<Guid>().ToHashSet();
        await RecordedAsync();
        ByTerms();
        foreach (var missed in leftOut.GroupBy(m => (m.Item, m.Moved)))
        {
            var (last, name) = (missed.MaxBy(m => m.Due), missed.Key.Item.Name);
            var amount = Web.MoneyText.Format(Math.Abs(last.Cents));
            gaps.Add(new(ForecastGapKind.DueLeftOut, name, (missed.Key.Moved
                    ? $"{amount} left on {Date(last.Due)} and hasn't reached the other account, so it isn't counted there."
                    : $"{amount} was due on {Date(last.Due)} and isn't in your transactions, so it isn't counted.")
                + (missed.Count() > 1 ? $" Neither are {missed.Count() - 1} before it." : "") + " If it was paid, choose the transaction that paid it; otherwise skip it.", missed.Key.Item.AccountId, missed.Key.Item.Id));
        }

        foreach (var id in records.Old.Keys.OrderBy(k => records.Of[k].Latest).ThenBy(k => k)) gaps.Add(new(ForecastGapKind.OldRecords, open[id].Name, OldText(records, id, madeUp.ContainsKey(id)), id) { DaysFilled = madeUp.ContainsKey(id) ? records.Old[id] : 0, FilledCents = madeUp.GetValueOrDefault(id) });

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
            // It was paid, at an amount that the item doesn't have.
            if (atAnother.Contains((item.Id, unpaid.Due))) return;
            var ends = item.OtherAccountId is { } end ? new[] { item.AccountId, end } : [item.AccountId];
            var kept = ends.Where(records.Of.ContainsKey).ToList();
            if (kept.All(a => records.Has(a, unpaid.Due)) || kept.Any(a => open[a].OpeningDate > unpaid.Due)) return;
            // Nothing says that an account which has been silent for months still pays or is paid.
            if (kept.Any(a => records.Old.GetValueOrDefault(a, 1) == 0 && records.Through(a) < unpaid.Due)) return;
            // One that usually has nothing for weeks isn't old yet when the others are, and hasn't shown it either.
            var unseen = kept.Any(records.Ends.ContainsKey) && kept.All(a => records.Has(a, unpaid.Due) || records.Of[a].Latest < unpaid.Due);
            if (unpaid.Due.DayNumber < start.DayNumber - (unseen ? MissingDays.Most : CatchUpDays)) return;
            var planned = pays.GetValueOrDefault(item.Id)?.NetPerPayCents ?? unpaid.PlannedCents;
            if (unseen && item.Kind != RecurringKind.Transfer && CameElsewhere(item, unpaid.Due, planned)) return;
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

            // What one balance has already is only missing on the other side.
            var typed = !unseen ? [] : kept.Where(a => records.Has(a, unpaid.Due)).ToList();
            if (typed.Count == 0) Move(item, planned);
            else if (typed.Contains(item.AccountId)) Post(item.Id, item.Name, item.OtherAccountId!.Value, -planned);
            else Post(item.Id, item.Name, item.AccountId, planned);
            if (!typed.Contains(item.AccountId)) lacks.Add((item.AccountId, unpaid.Due, planned, !unseen, Besides(item)));
            if (item.OtherAccountId is { } far && !typed.Contains(far)) lacks.Add((far, unpaid.Due, -planned, !unseen, Besides(item)));
            if (unseen)
            {
                foreach (var account in kept) Fill(madeUp, account, typed.Contains(account) ? 0 : account == item.AccountId ? planned : -planned);
            }
            else gaps.Add(new(ForecastGapKind.LatePaidFirst, item.Name, $"{Web.MoneyText.Format(Math.Abs(planned))} was due on {Date(unpaid.Due)} and isn't in your transactions yet, so it is paid on the first day.", item.AccountId, item.Id));
        }

        // One that has moved to another account, as after a change of bank, is in that one's balance.
        bool CameElsewhere(RecurringItemEntity item, DateOnly on, long planned)
        {
            var its = elsewhere[item.Id].Where(t => t.On >= on.AddDays(-records.Match.EarliestDays) && t.On <= on.AddDays(records.Match.DaysAfter) && !matched.Contains(t.Id) && IsNear(t.Cents, planned))
                .OrderBy(t => Math.Abs(t.On.DayNumber - on.DayNumber)).ThenBy(t => t.Id).ToList();
            return its.Count > 0 && matched.Add(its[0].Id);
        }

        bool IsNear(long cents, long planned) => Math.Sign(cents) == Math.Sign(planned) && Int128.Abs((Int128)cents - planned) * 100 <= Int128.Abs(planned) * records.Match.AmountPercent;

        // What was sent without a recurring item to an account that goes by recorded values, since its latest one, or to one whose own transactions don't go so far.
        async Task RecordedAsync()
        {
            var from = start.AddDays(-ShownDays);
            var valued = records.ValuedOn.Keys.Where(open.ContainsKey).Concat(records.Ends.Keys).ToList();
            var sent = await db.Transactions.AsNoTracking().Where(t => t.Date < start && t.Date >= from && t.TransferAccountId != null && valued.Contains(t.TransferAccountId.Value))
                .OrderBy(t => t.Date).ThenBy(t => t.Id).Select(t => new { t.Id, t.AccountId, t.Date, t.AmountCents, To = t.TransferAccountId!.Value }).ToListAsync(ct);
            foreach (var one in sent.Where(t => !matched.Contains(t.Id) && (records.ValuedOn.ContainsKey(t.To) || open[t.To].OpeningDate <= t.Date) && records.Through(t.To) < t.Date))
            {
                Post(one.Id, open.TryGetValue(one.AccountId, out var there) ? $"Transfer with {there.Name}" : "Transfer", one.To, -one.AmountCents);
                lacks.Add((one.To, one.Date, -one.AmountCents, false, false));
            }
        }

        // What a loan's own terms repaid while the account that pays it had no records, when no recurring transfer says it.
        void ByTerms()
        {
            foreach (var account in accounts.Where(a => a.Terms is LoanTerms).OrderBy(a => a.Id))
            {
                var (terms, own) = ((LoanTerms)account.Terms!, byLoan[account.Id]);
                if (own.TermsCents == 0 || own.Repayments.PerYear == 0 || records.Old.GetValueOrDefault(terms.PaidFrom) is not (> 0 and var missing) || items.Any(i => i.Kind == RecurringKind.Transfer && (i.AccountId == account.Id || i.OtherAccountId == account.Id))) continue;
                var typed = !records.Of.TryGetValue(account.Id, out var record) || record.Latest is null;
                var (from, cents) = (start.AddDays(-missing), Rates.Portion(own.TermsCents, 1, own.Repayments.PerYear));
                foreach (var on in own.Repayments.BackTo(from).Concat(own.Repayments.Between(from, start.AddDays(-1))).Where(d => d >= from && d < start && d >= open[account.Id].OpeningDate).Distinct().Order())
                {
                    if (!typed && records.Through(account.Id) >= on) continue;
                    var name = $"Repayment, {account.Name}";
                    if (typed) Post(account.Id, name, terms.PaidFrom, -cents);
                    else
                    {
                        flows.Add(OnFirstDay(account.Id, name, FlowKind.Transfer, terms.PaidFrom, account.Id, cents));
                        lacks.Add((account.Id, on, cents, false, false));
                    }

                    Fill(madeUp, terms.PaidFrom, -cents);
                }
            }
        }

        // From the item's account's side.
        void Move(RecurringItemEntity item, long cents)
        {
            if (item.OtherAccountId is not { } other) Post(item.Id, item.Name, item.AccountId, cents);
            else flows.Add(OnFirstDay(item.Id, item.Name, FlowKind.Transfer, cents < 0 ? item.AccountId : other, cents < 0 ? other : item.AccountId, cents));
        }

        void Post(Guid id, string name, Guid account, long cents) => flows.Add(OnFirstDay(id, name, cents < 0 ? FlowKind.Bill : FlowKind.Income, account, null, cents));

        Flow OnFirstDay(Guid id, string name, FlowKind kind, Guid account, Guid? to, long cents) => PlanBuilder.OnFirstDay(id, name, kind, account, to, cents, start);
    }

    /// <summary>The dates before the start that were paid at another amount, as a bill whose price went up.</summary>
    private async Task<HashSet<(Guid Item, DateOnly Due)>> PaidAtAnotherAmountAsync(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<ItemOccurrence> due, HashSet<Guid> matched, DateOnly start, CancellationToken ct)
    {
        var late = due.Where(d => d.Item.Kind != RecurringKind.Transfer && d.Occurrence.Due < start && d.Occurrence.State is not (OccurrenceState.Paid or OccurrenceState.Skipped)).Select(d => d.Item.Id).ToHashSet();
        var its = items.Where(i => late.Contains(i.Id) && i.MatchText.Length > 0).ToList();
        if (its.Count == 0) return [];
        var (accounts, first) = (its.Select(i => i.AccountId).Distinct().ToList(), start.AddDays(-ShownDays));
        var rows = await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= first && t.Date < start && t.TransferId == null && t.TransferAccountId == null && !db.PaymentAnswers.Any(a => a.TransactionId == t.Id))
            .Select(t => new Recurring.Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct);
        var paid = due.Where(d => d.Occurrence.PaidOn is not null).Select(d => (d.Item.Id, d.Occurrence.PaidOn)).ToHashSet();
        // In the averages one may be weeks from its date. That is too far to say that a bill isn't late: a council's other fee is no rates.
        return [.. AtAnotherAmount(its, rows, matched, paid, start.AddDays(-1)).Where(s => s.On >= s.Due.AddDays(-occurrences.Match.EarliestDays) && s.On <= s.Due.AddDays(occurrences.Match.DaysAfter)).Select(s => (s.Item, s.Due))];
    }

    /// <summary>
    /// What has the words of a bill or an income on another open account whose records aren't old, from after it was last on its own. An account that had about as much before that has one of its own,
    /// such as the other half of a pay or someone else's insurance with the same company. None when no account is old.
    /// </summary>
    private async Task<ILookup<Guid, (Guid Id, DateOnly On, long Cents)>> ElsewhereAsync(IReadOnlyList<RecurringItemEntity> items, Records records, HashSet<Guid> matched, CancellationToken ct)
    {
        var its = items.Where(i => i.Kind != RecurringKind.Transfer && i.MatchText.Length > 0 && records.Ends.ContainsKey(i.AccountId)).ToDictionary(i => i.Id);
        var fresh = records.Of.Keys.Where(a => !records.Ends.ContainsKey(a)).ToList();
        if (its.Count == 0 || fresh.Count == 0) return Array.Empty<(Guid Item, (Guid, DateOnly, long) It)>().ToLookup(t => t.Item, t => t.It);
        var (ids, first, last) = (its.Keys.ToList(), records.Start.AddDays(-ShownDays), records.Start.AddDays(-1));
        var like = (await (from t in db.Transactions
                       from i in db.RecurringItems
                       where ids.Contains(i.Id) && (t.AccountId == i.AccountId || fresh.Contains(t.AccountId))
                           && t.Date >= first && t.Date <= last && t.TransferId == null && t.TransferAccountId == null && t.MatchText.Contains(i.MatchText)
                       select new { Item = i.Id, t.Id, t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct))
            .Where(t => RecurringOccurrences.ToDue(its[t.Item], t.Date).PlannedCents is var planned && Math.Sign(t.AmountCents) == Math.Sign(planned) && PaymentMatch.IsAbout(t.AmountCents, planned)).ToList();
        var end = its.Values.ToDictionary(i => i.Id, i => like.Where(t => t.Item == i.Id && t.AccountId == i.AccountId).Select(t => (DateOnly?)t.Date).Max() ?? records.Ends[i.AccountId]);
        var others = like.Where(t => t.AccountId != its[t.Item].AccountId).ToList();
        var twins = others.Where(t => t.Date <= end[t.Item]).Select(t => (t.Item, t.AccountId)).ToHashSet();
        return others.Where(t => !twins.Contains((t.Item, t.AccountId)) && !matched.Contains(t.Id)).ToLookup(t => t.Item, t => (t.Id, t.Date, t.AmountCents));
    }

    /// <summary>Money that moved before the start and that the opening balances lack.</summary>
    private static Flow OnFirstDay(Guid id, string name, FlowKind kind, Guid account, Guid? to, long cents, DateOnly start) =>
        new(id, name, kind, account, to, Math.Abs(cents), new(Forecasting.Frequency.Once, start), Indexation.None, CaughtUp: true);

    /// <summary>What an account with old records is told. One that was changed for another looks the same, and only the household knows.</summary>
    private static string OldText(Records records, Guid id, bool isFilled, bool hasMoved = false)
    {
        var days = records.Old[id];
        return $"Its latest transaction is from {Date(records.Of[id].Latest!.Value)}{(records.Checks.TryGetValue(id, out var check) ? $", and its balance is known to {Date(check.On)}" : "")}. "
            + (days == 0 ? "That is too long ago to fill in the days since. " : !isFilled ? hasMoved ? "Other accounts seem to have taken over from it, so nothing was filled in. "
                    : !records.Of[id].IsMissingSome ? "It has too few transactions to say what is usual since then, so nothing was filled in. " : "What has happened since then isn't in its balance. "
                : hasMoved ? $"The {days} days since are filled in with what was due. Other accounts seem to have taken over what usually comes and goes, so that isn't filled in. "
                : !records.Of[id].IsMissingSome ? $"The {days} days since are filled in with what was due. It has too few transactions to say what else is usual. "
                : $"The {days} days since are filled in with what was due and what usually comes and goes. ")
            + "Import a newer file, or close the account if you don't use it any more.";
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
