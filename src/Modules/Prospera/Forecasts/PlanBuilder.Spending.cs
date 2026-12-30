using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;
using CardTerms = Prospera.Forecasting.CardTerms;
using GrowthTerms = Prospera.Forecasting.GrowthTerms;
using Indexation = Prospera.Forecasting.Indexation;
using LoanTerms = Prospera.Forecasting.LoanTerms;
using SavingsTerms = Prospera.Forecasting.SavingsTerms;

namespace Prospera.Server.Forecasts;

/// <summary>
/// Whole weeks, from a Monday to a Sunday whatever day the home's own weeks start on: only averages are taken of them, and a forecast isn't another one for
/// where the budget cuts its weeks.
/// </summary>
internal sealed record Weeks(DateOnly From, DateOnly To)
{
    public const int Most = 13;

    public int Count => (To.DayNumber - From.DayNumber + 1) / 7;

    /// <summary>
    /// The last full weeks there are records for, thirteen at most. A week that the latest transaction is in may still be
    /// missing some, so the weeks end before it unless that is its Sunday. Null when there isn't one.
    /// </summary>
    public static Weeks? Of(DateOnly recordsBegin, DateOnly latest, DateOnly start)
    {
        var end = BudgetCalendar.WeekStart(latest < start ? latest.AddDays(1) : start, DayOfWeek.Monday);
        var (first, began) = (end.AddDays(-7 * Most), BudgetCalendar.WeekStart(recordsBegin.AddDays(6), DayOfWeek.Monday));
        if (began > first) first = began;
        return first < end ? new(first, end.AddDays(-1)) : null;
    }

    /// <summary>A total as an amount a week: rounded up for money out and down for money in, so a plan errs towards caution.</summary>
    public long Average(long cents, bool moneyOut) => cents <= 0 ? 0 : (cents + (moneyOut ? Count - 1 : 0)) / Count;
}

/// <summary>What the forecast takes week-to-week spending from: envelopes, or recent transactions where there are none.</summary>
public sealed partial class PlanBuilder
{
    /// <param name="Main">The everyday account it spends from: the one with the most transactions lately, which can be an offset that is in the budget. Null when it has no cash account.</param>
    /// <param name="HasEnvelopes">Whether any envelope is running or still to start.</param>
    /// <param name="History">The weeks its averages are of; null when there isn't a full one.</param>
    /// <param name="Since">Its first transaction, before which nobody can say what was there.</param>
    private sealed record SpendingBudget(string Name, BudgetScheme Scheme, IReadOnlyList<Guid> Accounts, Guid? Main, bool HasEnvelopes, Weeks? History, DateOnly? Since);

    /// <summary>Whether an account that a budget has is spent from. An offset is only in one when it is.</summary>
    private static bool IsEveryday(AccountKind kind) => kind is AccountKind.Transaction or AccountKind.Offset;

    /// <summary>Every budget that has an open account, whether or not anyone has set it up.</summary>
    private async Task<IReadOnlyList<SpendingBudget>> BudgetsAsync(Dictionary<Guid, AccountEntity> open, DateOnly start, CancellationToken ct)
    {
        var accounts = (await budgetLines.AccountsAsync(ct)).Where(a => open.ContainsKey(a.Key)).ToLookup(a => a.Value, a => a.Key);
        var stored = await db.Budgets.AsNoTracking().ToDictionaryAsync(b => b.Id, ct);
        var names = await db.People.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var since = start.AddDays(-7 * Weeks.Most);
        var used = await db.Transactions.Where(t => t.Date < start).GroupBy(t => t.AccountId)
            .Select(g => new { g.Key, First = g.Min(t => t.Date), Latest = g.Max(t => t.Date), Lately = g.Count(t => t.Date >= since) }).ToDictionaryAsync(g => g.Key, ct);
        var budgets = new List<SpendingBudget>();
        foreach (var own in accounts.OrderBy(a => a.Key))
        {
            var budget = stored.GetValueOrDefault(own.Key) ?? new() { Id = own.Key, StartWeek = BudgetCalendar.WeekStart(start, DayOfWeek.Monday) };
            var scheme = await budgetLines.SchemeAsync(budget, ct);
            var main = own.Where(id => open[id].Kind.HoldsCash()).OrderBy(id => IsEveryday(open[id].Kind) ? 0 : 1)
                .ThenByDescending(id => used.GetValueOrDefault(id)?.Lately ?? 0).ThenBy(id => id).Select(id => (Guid?)id).FirstOrDefault();
            var active = own.Where(used.ContainsKey).ToList();
            var history = active.Count == 0 ? null : Weeks.Of(active.Min(id => open[id].OpeningDate), active.Max(id => used[id].Latest), start);
            budgets.Add(new(own.Key == BudgetEntity.JointId ? "Joint" : names[own.Key], scheme, [.. own], main, scheme.Envelopes.Any(e => !(e.ArchivedFrom <= start)), history, active.Count == 0 ? null : active.Min(id => used[id].First)));
        }

        return budgets;
    }

    /// <summary>How a loan without terms has moved lately, and is taken to go on moving until nothing is owed.</summary>
    /// <param name="Flows">What moves its balance: on the loan only, so that no money comes in or goes out.</param>
    /// <param name="Last">The day it is cleared, after which nothing is paid to it; null when that isn't in sight.</param>
    private sealed record PaidDown(IReadOnlyList<Flow> Flows, DateOnly? Last);

    /// <summary>
    /// The loans without terms whose own transactions say how fast they are being paid off: repayments less interest and fees, as
    /// an average. Each one's gap is made to say so. A loan that more was drawn from at once than was repaid says nothing.
    /// </summary>
    private async Task<Dictionary<Guid, PaidDown>> PaidDownAsync(IReadOnlyList<PlanAccount> loans, IReadOnlyList<Flow> caughtUp, Dictionary<Guid, AccountEntity> open, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var found = new Dictionary<Guid, PaidDown>();
        if (loans.Count == 0 || await db.Transactions.Where(t => t.Date < start).MaxAsync(t => (DateOnly?)t.Date, ct) is not { } imported) return found;
        var ids = loans.Select(l => l.Id).ToList();
        var since = start.AddDays(-2 * 7 * Weeks.Most);
        var rows = (await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.Date >= since && t.Date < start)
            .Select(t => new { t.AccountId, t.Date, t.AmountCents }).ToListAsync(ct)).ToLookup(t => t.AccountId);
        foreach (var loan in loans)
        {
            // What the first day brings up to date is paid by then.
            var balance = loan.OpeningCents + caughtUp.Sum(f => f.ToAccount == loan.Id || (f.Account == loan.Id && f.Kind == FlowKind.Income) ? f.AmountCents : f.Account == loan.Id ? -f.AmountCents : 0);
            if (!rows[loan.Id].Any() || balance >= 0) continue;
            // Most loans have nothing for weeks at a time, so a quiet month doesn't mean that some are missing.
            var latest = rows[loan.Id].Max(t => t.Date).AddDays(31);
            if (Weeks.Of(open[loan.Id].OpeningDate, latest < imported ? latest : imported, start) is not { } weeks) continue;
            var own = rows[loan.Id].Where(t => t.Date >= weeks.From && t.Date <= weeks.To).Select(t => t.AmountCents).ToList();
            var repaid = own.Where(c => c > 0).Sum();
            if (repaid == 0 || -own.Min() > repaid) continue;

            var net = own.Sum();
            var average = weeks.Average(Math.Abs(net), moneyOut: net < 0);
            var (first, name, owed) = (OnMonday(start), "Repayments less interest and fees", -balance);
            Flow Moving(FlowKind kind, long cents, Schedule when) => new(loan.Id, name, kind, loan.Id, null, cents, when, Debt: kind == FlowKind.Income ? loan.Id : null);
            if (net < 0) found[loan.Id] = new([Moving(FlowKind.Bill, average, new(Forecasting.Frequency.Weekly, first))], null);
            else if (average == 0) found[loan.Id] = new([], null);
            else
            {
                // The last one is what is left.
                var (whole, left) = Math.DivRem(owed, average);
                var days = 7 * (whole - (left == 0 ? 1 : 0));
                DateOnly? cleared = first.DayNumber + days < DateOnly.MaxValue.DayNumber ? first.AddDays((int)days) : null;
                var flows = new List<Flow>();
                if (whole > 0) flows.Add(Moving(FlowKind.Income, average, new(Forecasting.Frequency.Weekly, first, left == 0 ? cleared : cleared?.AddDays(-7))));
                if (left > 0 && cleared is { } end) flows.Add(Moving(FlowKind.Income, left, new(Forecasting.Frequency.Once, end)));
                found[loan.Id] = new(flows, cleared);
            }

            var at = gaps.FindIndex(g => g.AccountId == loan.Id && g.Kind is ForecastGapKind.NoTerms or ForecastGapKind.NoPayingAccount);
            gaps[at] = gaps[at] with
            {
                Message = (gaps[at].Kind == ForecastGapKind.NoPayingAccount ? "The account it is paid from is closed" : "Without its rate and term it can't be projected properly")
                    + ", so what is owed goes on changing by the average of these weeks: repayments less interest and fees. "
                    + (gaps[at].Kind == ForecastGapKind.NoPayingAccount ? "Choose an open account to pay it from." : "Enter its rate and term."),
                WeeklyCents = net < 0 ? -average : average,
                Over = weeks,
            };
        }

        return found;
    }

    /// <summary>What to say of an envelope's money that nothing needs from a day on.</summary>
    internal static string Freed(long weekly, string why, DateOnly on) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Web.MoneyText.Format(weekly)} a week is freed once {why} in {on:MMMM yyyy}, so it isn't spent from then on. Give it another job in the budget if you will spend it.");

    /// <summary>The first Monday from a day on, that day included.</summary>
    private static DateOnly OnMonday(DateOnly day) => BudgetCalendar.WeekStart(day.AddDays(6), DayOfWeek.Monday);

    private static Schedule Until(Schedule schedule, DateOnly? last) => last is { } end && !(schedule.Last <= end) ? schedule with { Last = end } : schedule;

    /// <summary>
    /// A flow with nothing going on or coming off a loan or card without terms. What such a loan is paid leaves the cash account
    /// when the loan's own history brings it down, and is left out when the loan stands still, so that net worth doesn't fall by
    /// it. What a card buys is taken from the budget's main account. Null when nothing is left of it.
    /// </summary>
    private static Flow? Standing(Flow flow, HashSet<Guid> still, Dictionary<Guid, PaidDown> paidDown, IReadOnlyList<SpendingBudget> budgets)
    {
        if (flow.Kind != FlowKind.Transfer)
            return still.Contains(flow.Account) ? (MainOf(flow.Account, budgets) is { } main ? flow with { Account = main } : null) : flow;
        var to = flow.ToAccount!.Value;
        if (!still.Contains(flow.Account) && !still.Contains(to)) return flow;
        // A card's purchases have left the main account already, so paying it off would count them again.
        return !still.Contains(flow.Account) && paidDown.TryGetValue(to, out var loan)
            ? flow with { Kind = FlowKind.Bill, ToAccount = null, Debt = to, Index = Indexation.None, Schedule = Until(flow.Schedule, loan.Last) } : null;
    }

    private static Guid? MainOf(Guid account, IReadOnlyList<SpendingBudget> budgets) => budgets.FirstOrDefault(b => b.Accounts.Contains(account))?.Main;

    /// <summary>
    /// Where each envelope's money goes, once. Its weekly amounts first pay the bills, transfers and repayments it covers, which
    /// are in the forecast by themselves. Of what is left, an account it covers that nothing recurring pays gets its share, and
    /// the rest is spent. An envelope that covers only accounts spends nothing: all that is left goes to them. What is left
    /// changes on the day that a bill changes its amount. Repayments are taken off as the forecast goes, when they are paid from
    /// the budget. What pays a bill that ends is freed, not spent, and all of it is once nothing it covers goes on.
    /// </summary>
    /// <param name="items">Without the transfers that a loan's or card's own terms make: those are taken off as the terms say.</param>
    /// <param name="spends">The envelopes with spending of their own, besides what is paid by itself.</param>
    /// <param name="averages">What lately went from a budget to an account that nothing recurring pays, a week.</param>
    private static List<SpendingLine> EnvelopeLines(IReadOnlyList<SpendingBudget> budgets, IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<PlanAccount> accounts,
        Dictionary<(Guid Budget, Guid Account), long> averages, HashSet<Guid> spends, DateOnly start, List<Gap> gaps)
    {
        var lines = new List<SpendingLine>();
        var changes = items.SelectMany(i => i.Amounts.Select(a => a.From).Concat(i.LastDue is { } last ? [last.AddDays(1)] : [])).Where(d => d > start).Distinct().Order().ToList();
        foreach (var budget in budgets)
        {
            if (budget is not { HasEnvelopes: true, Main: { } main }) continue;
            var setAside = new List<(string Name, long Weekly)>();
            foreach (var envelope in budget.Scheme.Envelopes.Where(e => !(e.ArchivedFrom <= start)))
            {
                var begins = budget.Scheme.StartOf(envelope);
                var own = items.Select(i => (Item: i, Last: LastOf(i))).Where(i => Weekly(i.Item, i.Last is { } last && last < start ? last : start) > 0).ToList();

                long Weekly(RecurringItemEntity item, DateOnly day) => budget.Scheme.BillsWeekly(envelope, [item], day);

                // What a bill came to goes on being kept for it after its last date, if the amount was set while it ran.
                long Bill((RecurringItemEntity Item, DateOnly? Last) i, DateOnly day, DateOnly set) => i.Last < day ? i.Last >= set ? Weekly(i.Item, i.Last.Value) : 0 : Weekly(i.Item, day);

                long Bills(DateOnly day, DateOnly set) => own.Sum(i => Bill(i, day, set));

                var covered = accounts.Where(a => budget.Scheme.OfTransfer(a.Id, false, begins)?.EnvelopeId == envelope.Id).ToList();
                var repayments = covered.Where(a => PaidFrom(a) is { } from && budget.Scheme.IsOurs(from)).Select(a => a.Id).ToList();
                var repays = repayments.Count == 0 ? null : new Repays(repayments);
                var assets = covered.Where(a => a.Type is not (AccountType.Loan or AccountType.Card or AccountType.OtherDebt)).ToList();
                var unpaid = assets.Where(a => !items.Any(i => Pays(i, a.Id))).ToList();
                // What is paid to a debt without terms leaves the everyday account as spending, so such an envelope spends some.
                var onlyAccounts = envelope.Categories.Count == 0 && assets.Count > 0 && covered.All(a => assets.Contains(a) || repayments.Contains(a.Id));
                var into = onlyAccounts && unpaid.Count == 0 ? assets : unpaid;
                var went = into.Select(a => averages.GetValueOrDefault((budget.Scheme.Budget.Id, a.Id))).ToList();

                var amounts = envelope.Amounts.OrderBy(a => a.FromWeek).ToList();
                var said = false;
                for (var i = 0; i < amounts.Count; i++)
                {
                    var from = amounts[i].FromWeek > begins ? amounts[i].FromWeek : begins;
                    DateOnly? to = i + 1 < amounts.Count ? amounts[i + 1].FromWeek.AddDays(-1) : null;
                    if (envelope.ArchivedFrom is { } archived && !(to < archived)) to = archived.AddDays(-1);
                    // An amount that is still to come was decided as at its own week.
                    DateOnly? later = from > start ? from : null;
                    var bills = new List<(DateOnly From, long Weekly, bool GoOn, IReadOnlyList<KeptBill> Each)>();
                    foreach (var day in changes.Prepend(start))
                    {
                        var (weekly, goOn) = (Bills(day, amounts[i].FromWeek), into.Count > 0 || spends.Contains(envelope.Id) || own.Any(i => !(i.Last < day)));
                        if (bills.Count == 0 || bills[^1].Weekly != weekly || bills[^1].GoOn != goOn)
                            bills.Add((day, weekly, goOn, [.. own.Select(o => new KeptBill(o.Item.Id, Bill(o, day, amounts[i].FromWeek)))]));
                    }

                    for (var j = 0; j < bills.Count; j++)
                    {
                        var first = j > 0 && !(later > bills[j].From) ? bills[j].From : later;
                        var last = j + 1 < bills.Count && !(to < bills[j + 1].From) ? bills[j + 1].From.AddDays(-1) : to;
                        var left = amounts[i].WeeklyCents - bills[j].Weekly;
                        if (last < (first ?? start)) continue;
                        if (left <= 0)
                        {
                            // Nothing is spent, but a scenario can set it to more.
                            var goesTo = onlyAccounts ? into[0].Id : (Guid?)null;
                            lines.Add(new(envelope.Id, envelope.Name, main, 0, From: first, To: last, AmountAsAt: later, Repays: repays, ToAccount: goesTo, Kept: Rest(bills[j])));
                            continue;
                        }

                        var idle = !bills[j].GoOn;
                        // Nothing it pays for goes on. One that never paid for anything by itself is money put aside to spend.
                        if (idle && repays is null && own.Any(o => o.Last >= amounts[i].FromWeek)) continue;
                        var line = new SpendingLine(envelope.Id, envelope.Name, main, left, From: first, To: last, AmountAsAt: later, Repays: repays is null ? null : repays with { Only = idle }, Kept: Rest(bills[j]));
                        var parts = Parts(left, went, onlyAccounts);
                        var share = 10_000;
                        foreach (var (account, cents) in into.Zip(parts).Where(p => p.Second > 0))
                        {
                            // The repayments come off each part by its size, so once from them all.
                            var its = line.WeeklyCents == cents ? share : (int)Rates.Portion(10_000, cents, left);
                            lines.Add(line with { WeeklyCents = cents, ToAccount = account.Id, Repays = line.Repays is null ? null : line.Repays with { ShareBp = its }, Kept = Rest(bills[j], its) });
                            share -= its;
                            line = line with { WeeklyCents = line.WeeklyCents - cents, Repays = line.Repays is null ? null : line.Repays with { ShareBp = share }, Kept = Rest(bills[j], share) };
                            if (!said && unpaid.Contains(account))
                            {
                                gaps.Add(new(ForecastGapKind.EnvelopeTransfer, account.Name,
                                    $"The envelope {envelope.Name} covers it and no recurring transfer pays it, so {(onlyAccounts ? "what the envelope has goes" : "what lately went there goes on going")} there. Add the transfer if it should be another amount.",
                                    account.Id, WeeklyCents: cents));
                            }
                        }

                        if (line.WeeklyCents > 0) lines.Add(line);
                        if (!said && line.WeeklyCents > 0 && envelope.Kind == EnvelopeKind.SetAside && bills[j].Weekly == 0 && repays is null) setAside.Add((envelope.Name, line.WeeklyCents));
                        said = true;
                    }
                }

                foreach (var (item, last) in own.Where(o => o.Last >= start).OrderBy(o => o.Last))
                {
                    if (amounts.LastOrDefault(a => a.FromWeek <= last) is not { } amount) continue;
                    var all = repays is null && into.Count == 0 && !spends.Contains(envelope.Id) && own.All(o => o.Last <= last);
                    var freed = Weekly(item, last!.Value) + (all ? Math.Max(0, amount.WeeklyCents - Bills(last.Value, amount.FromWeek)) : 0);
                    gaps.Add(new(ForecastGapKind.EnvelopeFreed, envelope.Name, Freed(freed, $"{item.Name} ends", last.Value), ItemId: item.Id, WeeklyCents: freed, Ends: last));
                }
            }

            if (setAside.Count > 0)
            {
                gaps.Add(new(ForecastGapKind.SetAsideSpent, budget.Name,
                    $"What is set aside in {Web.AccountText.List([.. setAside.Select(e => e.Name)])} counts as spent week by week, because it is money to be spent. Until you spend it, your accounts hold more than this shows.",
                    main, WeeklyCents: setAside.Sum(e => e.Weekly)));
            }
        }

        return lines;

        static Guid? PaidFrom(PlanAccount account) => account.Terms switch { LoanTerms loan => loan.PaidFrom, CardTerms card => card.PaidFrom, _ => null };

        static Kept? Rest((DateOnly From, long Weekly, bool GoOn, IReadOnlyList<KeptBill> Each) bills, int share = 10_000) =>
            bills.Each.Count == 0 && share == 10_000 ? null : new(bills.Weekly, share, bills.Each);

        // The last date an item is due, which its end may be after.
        static DateOnly? LastOf(RecurringItemEntity item)
        {
            if (item.LastDue is not { } end || item.Schedule.PerYear == 0) return null;
            var day = item.Schedule.NextAfter(end.AddDays(-372 / item.Schedule.PerYear - 1));
            while (day is { } due && item.Schedule.NextAfter(due) is { } next) day = next;
            return day;
        }

        bool Pays(RecurringItemEntity item, Guid account) => item.Kind == RecurringKind.Transfer && item.Schedule.NextAfter(start.AddDays(-1)) is not null
            && (item.AmountOn(start).AmountCents < 0 ? item.OtherAccountId : item.AccountId) == account;

        // All of an amount, as the money lately went or else evenly; or what lately went, as far as the amount goes.
        static List<long> Parts(long left, List<long> went, bool all)
        {
            var (parts, total, rest) = (new List<long>(), went.Sum(), left);
            for (var i = 0; i < went.Count; i++)
            {
                var part = !all ? Math.Min(rest, went[i]) : i == went.Count - 1 ? rest : total > 0 ? Rates.Portion(left, went[i], total) : left / went.Count;
                parts.Add(part = Math.Min(part, rest));
                rest -= part;
            }

            return parts;
        }
    }

    /// <summary>What the envelopes would have had spent from them since the records of the accounts end, and what they would have put into others.</summary>
    /// <param name="went">What each budget spent in the weeks its averages are of.</param>
    private static void AddMissing(IReadOnlyList<SpendingLine> lines, IReadOnlyList<SpendingBudget> budgets, Dictionary<Guid, IReadOnlyList<(Guid Account, DateOnly On, long Cents, bool ForAll)>> went, Dictionary<Guid, LoanRepaid> byLoan,
        Records records, DateOnly start, List<Flow> flows, FilledIn filled)
    {
        if (records.Old.Count == 0 && records.Lately.Count == 0) return;
        var now = lines.Where(l => !(l.From > start) && !(l.To < start)).ToList();
        foreach (var budget in budgets.Where(b => b is { HasEnvelopes: true, Main: not null }))
        {
            var (main, own) = (budget.Main!.Value, now.Where(l => budget.Scheme.Envelopes.Any(e => e.Id == l.Id)).ToList());
            var weekly = own.Where(l => l.ToAccount is null).Sum(Left);
            var covered = budget.History is { } weeks ? MissingDays.Of(weeks, went.GetValueOrDefault(budget.Scheme.Budget.Id, []), records.Often.Ends) : null;
            if (covered is not null) filled.Moved.UnionWith(covered.Moved);
            AddMissing(budget, MissingDays.Lacking(weekly, covered, records.Often.Old, main, moneyOut: true), moneyOut: true, start, flows, filled);
            filled.NotYetCents -= MissingDays.Lacking(weekly, covered, records.Lately, main, moneyOut: true).Values.Sum();
            foreach (var into in own.Where(l => l.ToAccount is not null))
                AddMissingBetween(Between(into.Id, into.ToAccount!.Value), $"Transfers to {records.Open[into.ToAccount.Value].Name}", main, into.ToAccount.Value, Left(into), records, start, flows, filled);
        }

        // The repayments that come out of an envelope are filled in by themselves.
        long Left(SpendingLine line) => line.Repays is not { } repays ? line.WeeklyCents
            : Math.Max(0, line.WeeklyCents - Rates.Portion(repays.Accounts.Sum(a => byLoan.TryGetValue(a, out var loan) ? (loan.TermsCents + 51) / 52 : 0), repays.ShareBp, 10_000));
    }

    /// <summary>What a budget's old accounts lack, on its main one, where all it earns and spends is.</summary>
    private static void AddMissing(SpendingBudget budget, IReadOnlyDictionary<Guid, long> lacks, bool moneyOut, DateOnly start, List<Flow> flows, FilledIn filled)
    {
        if (lacks.Count == 0) return;
        foreach (var (account, cents) in lacks) Fill(filled.Cents, account, moneyOut ? -cents : cents);
        flows.Add(OnFirstDay(budget.Scheme.Budget.Id, moneyOut ? "Usual spending since the last file" : "Usual money in since the last file", moneyOut ? FlowKind.Bill : FlowKind.Income, budget.Main!.Value, null, lacks.Values.Sum(), start));
    }

    /// <summary>What usually moves between two accounts, for the days that neither has shown.</summary>
    private static void AddMissingBetween(Guid id, string name, Guid from, Guid to, long weekly, Records records, DateOnly start, List<Flow> flows, FilledIn filled)
    {
        var ((both, left), (_, came)) = (records.Unseen(from, to), records.Unseen(to, from));
        var here = (From: records.Open.ContainsKey(from), To: records.Open.ContainsKey(to));
        Add(both, here is (true, true) ? FlowKind.Transfer : here.From ? FlowKind.Bill : FlowKind.Income, here.From ? from : to, here is (true, true) ? to : null);
        Add(left, FlowKind.Bill, from, null);
        Add(came, FlowKind.Income, to, null);

        void Add(int days, FlowKind kind, Guid account, Guid? other)
        {
            if (MissingDays.Part(weekly, days, moneyOut: true) is not (> 0 and var cents)) return;
            flows.Add(OnFirstDay(id, $"{name} since the last file", kind, account, other, cents, start));
            if (records.Old.ContainsKey(from)) Fill(filled.Cents, from, account == from ? -cents : 0);
            if (records.Old.ContainsKey(to)) Fill(filled.Cents, to, account == to || other == to ? cents : 0);
        }
    }

    /// <summary>An account that is taken to be out of use, though it isn't closed.</summary>
    /// <param name="IsReplaced">Whether others seem to have taken over from it. If not, it had nothing for so long.</param>
    internal sealed record OutOfUse(Guid Id, string Name, DateOnly Latest, bool IsReplaced);

    /// <summary>The likely range with what is only known once the envelopes' missing days are filled in too.</summary>
    private static LikelyRange? Completed(LikelyRange? range, FilledIn filled, Records records, DateOnly start) => range is null ? null : range with
    {
        NotYetCents = filled.NotYetCents,
        // By what is known of each, so that one which isn't open or has no payments left says nothing instead of failing the forecast.
        If = range.Range is null ? [] : [.. Signals.Likely.OutOfUse(range.Shares, filled.Moved, id => records.Of.GetValueOrDefault(id)?.Latest, start)
            .SelectMany(id => records.Open.TryGetValue(id, out var its) && records.Of.GetValueOrDefault(id)?.Latest is { } latest ? new[] { new OutOfUse(id, its.Name, latest, filled.Moved.Contains(id)) } : [])],
    };

    /// <summary>The likely range of the money at hand, or what it waits for.</summary>
    /// <param name="Range">Null when there is none.</param>
    /// <param name="After">The day after the last that is known: its width counts from there.</param>
    /// <param name="For">The budgets it waits for, when it is for some of them only, or the accounts that need a newer file.</param>
    internal sealed record LikelyRange(Signals.Likely? Range, DateOnly After, LikelyRangeWait Waits, IReadOnlyList<string> For)
    {
        /// <summary>What usually came or went since a file from this week, which the forecast hasn't filled in.</summary>
        public long NotYetCents { get; init; }

        /// <summary>What went through each account.</summary>
        public IReadOnlyList<Signals.AccountShare> Shares { get; init; } = [];

        /// <summary>The accounts that it takes to be out of use, and only holds if they are.</summary>
        public IReadOnlyList<OutOfUse> If { get; init; } = [];

        /// <summary>Between what the money at hand is likely to be on a day. What isn't filled in moves only the side that it is on.</summary>
        public (long Low, long High)? On(DateOnly day, long cents) => Range is null ? null
            : Range.Half(day.DayNumber - After.DayNumber) is var half ? (cents - half + Math.Min(0, NotYetCents), cents + half + Math.Max(0, NotYetCents)) : null;
    }

    /// <summary>What was filled in for the accounts with old records.</summary>
    /// <param name="Cents">What it adds to each, or takes off when it is less than zero.</param>
    /// <param name="Moved">Those that the others have taken over from, for which nothing usual is.</param>
    private sealed record FilledIn(Dictionary<Guid, long> Cents, HashSet<Guid> Moved)
    {
        /// <summary>What usually comes and goes in the few days that a file from this week lacks. It isn't filled in, and only the likely range counts it.</summary>
        public long NotYetCents { get; set; }
    }

    private static void Fill(Dictionary<Guid, long> filled, Guid account, long cents) => filled[account] = filled.GetValueOrDefault(account) + cents;

    /// <summary>The accounts that are told of old records say when their days are filled in.</summary>
    private static void SayFilled(Records records, FilledIn filled, List<Gap> gaps)
    {
        for (var i = 0; i < gaps.Count; i++)
        {
            if (gaps[i] is not { Kind: ForecastGapKind.OldRecords, AccountId: { } id }) continue;
            if (!filled.Cents.TryGetValue(id, out var cents))
            {
                if (filled.Moved.Contains(id)) gaps[i] = gaps[i] with { Message = OldText(records, id, gaps[i].DaysFilled > 0, hasMoved: true) };
                continue;
            }

            gaps[i] = gaps[i] with { FilledCents = gaps[i].FilledCents + cents, Message = OldText(records, id, isFilled: true), DaysFilled = records.Old[id] };
        }
    }

    /// <summary>
    /// Stands recent weeks in for what nobody has entered: spending where a budget has no envelopes, all money in besides its
    /// recurring income, and transfers where nothing recurring makes them. What is like a recurring item's payments is left out of
    /// all three, even from before the item's first date, because the item is in the forecast by itself. Payments that look like
    /// transfers are that here before anyone links them, as many as there can be: they are neither spending nor income. What
    /// comes seldom counts for as often as it comes, and a one-off isn't repeated (<see cref="RecentPayments"/>).
    /// </summary>
    /// <param name="paidNone">The accounts that are paid no interest now, so what they were paid before isn't income to come.</param>
    /// <param name="taxed">Whether the run works tax out, and so pays its refunds itself.</param>
    /// <param name="balances">How far the opening balances go. What is averaged here is filled in for the days that an old one lacks.</param>
    private async Task<(List<Flow> Flows, List<SpendingLine> Spending, Dictionary<(Guid Budget, Guid Account), long> Covered, HashSet<Guid> Spends, Judged? Judged, IReadOnlyList<AnsweredPayment> Answered, Dictionary<Guid, IReadOnlyList<(Guid Account, DateOnly On, long Cents, bool ForAll)>> Went, FilledIn Filled, LikelyRange? Likely)> HistoryAsync(IReadOnlyList<SpendingBudget> budgets, Dictionary<Guid, AccountEntity> open, Dictionary<Guid, string> outside,
        IReadOnlyList<PlanAccount> accounts, HashSet<Guid> paidNone, List<RecurringItemEntity> items, IReadOnlyList<RecurringItemEntity> every, HashSet<Guid> repaid, HashSet<Guid> still, Dictionary<Guid, PaidDown> paidDown, Dictionary<Guid, LoanRepaid> byLoan, bool taxed, Records balances, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var match = occurrences.Match;
        var (flows, spending) = (new List<Flow>(), new List<SpendingLine>());
        var known = budgets.Where(b => b is { History: not null, Main: not null }).ToList();
        foreach (var budget in budgets.Where(b => b is { HasEnvelopes: false, History: null, Main: not null }))
        {
            gaps.Add(new(ForecastGapKind.NoHistory, budget.Name,
                "There are no envelopes and no full week of transactions, so its spending isn't in the forecast. Import transactions or set up envelopes.", budget.Main));
        }

        foreach (var budget in budgets.Where(b => b.Main is not null))
        {
            var others = budget.Accounts.Where(id => id != budget.Main && IsEveryday(open[id].Kind)).Select(id => open[id].Name).Order(StringComparer.Ordinal).ToList();
            if (others.Count == 0) continue;
            gaps.Add(new(ForecastGapKind.OneEverydayAccount, budget.Name,
                $"This budget's money is all counted on {open[budget.Main!.Value].Name}, the one used most lately, so the {(others.Count == 1 ? "line" : "lines")} of {string.Join(" and ", others)} {(others.Count == 1 ? "isn't a forecast" : "aren't forecasts")} by {(others.Count == 1 ? "itself" : "themselves")}.", budget.Main));
        }

        var covered = new Dictionary<(Guid, Guid), long>();
        // Without records nothing says that an envelope's categories have no spending.
        var spends = budgets.Where(b => b is { HasEnvelopes: true, History: null }).SelectMany(b => b.Scheme.Envelopes).Where(e => e.Categories.Count > 0).Select(e => e.Id).ToHashSet();
        // What each budget spent and from which account, and the accounts whose missing days are filled in.
        var (spentFrom, filled) = (new Dictionary<Guid, IReadOnlyList<(Guid Account, DateOnly On, long Cents, bool ForAll)>>(), new FilledIn([], []));
        if (known.Count == 0) return (flows, spending, covered, spends, null, [], spentFrom, filled, null);
        var (first, last) = (known.Min(b => b.History!.From), known.Max(b => b.History!.To));
        var (matched, times, stood) = await RecurringAsync(every, [.. open.Keys], first, last, ct);
        var changed = TellChanged();
        // To find what changed, and how well this would have done, it reads further back at once. What is older is in no figure by itself.
        var (isOn, hasSeasons) = (home.Get(ProsperaSettings.LeaveOutUnusual), home.Get(ProsperaSettings.ExpectDearMonths));
        var readFrom = isOn || hasSeasons ? last.AddDays(1 - (7 * Signals.Hindsight.WeeksRead)) : first;
        if (readFrom > first) readFrom = first;
        var recent = db.Transactions.AsNoTracking().Where(t => t.Date >= readFrom && t.Date <= last);
        var lines = await (from l in CategoryLines.Query(db, recent.Where(t => t.TransferId == null && t.TransferAccountId == null))
                           join t in db.Transactions on l.TransactionId equals t.Id
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           select new HistoryLine(l.TransactionId, l.AccountId, l.Date, l.AmountCents, l.CategoryId, l.ForBudgetId, (CategoryKind?)c!.Kind, c!.Name, t.MatchText)).ToListAsync(ct);
        var older = lines.Where(l => l.Date < first).ToList();
        lines.RemoveAll(l => l.Date < first || matched.Contains(l.TransactionId));
        var weekly = new Schedule(Forecasting.Frequency.Weekly, OnMonday(start));
        var suggested = await UnlinkedAsync([.. open.Keys], ct);
        // Someone who said whom a payment was for, or gave it a category, has said that it was spent or earned.
        var said = lines.Where(l => l.ForBudgetId is not null).Select(l => l.TransactionId).ToHashSet();
        var likely = suggested.Where(s => s.IsOpen && !matched.Contains(s.Out.Id) && !matched.Contains(s.In.Id) && !said.Contains(s.Out.Id) && !said.Contains(s.In.Id)).ToDictionary(s => (s.Out.Id, s.In.Id));
        // Of two equal moves on one day nobody can say which is which, but neither is income.
        var pairs = TransferMatcher.Most([.. likely.Keys.Select(k => new Transactions.Suggestion(k.Item1, k.Item2, false))]).Select(s => likely[(s.OutId, s.InId)]).ToList();
        var paired = pairs.SelectMany(s => new[] { s.Out.Id, s.In.Id }).ToHashSet();
        lines.RemoveAll(l => paired.Contains(l.TransactionId));
        // Interest, dividends and tax refunds that the run pays by itself, and interest that has stopped.
        var earning = accounts.Where(a => a.Terms is SavingsTerms terms && (terms.BonusBp > 0 || terms.BaseRates.Any(r => r.RateBp > 0))).Select(a => a.Id).Concat(paidNone).ToHashSet();
        var dividends = accounts.Select(a => a.Terms is GrowthTerms { IncomeYieldBp: > 0, IncomePaidTo: { } into } ? into : (Guid?)null).OfType<Guid>().ToHashSet();
        lines.RemoveAll(PaysItself);
        var records = await RecordsAsync(matched, paired, start, ct);
        // Those in the recent weeks are told already. What a bill or pay stood for before them says nothing of whether something else ever came before, even when the item only begins later.
        var answers = await db.PaymentAnswers.AsNoTracking().ToDictionaryAsync(a => a.TransactionId, ct);
        var usual = !isOn && !hasSeasons ? [] : LikeItems(every, [.. older.GroupBy(l => l.TransactionId).Select(t => new Recurring.Candidate(t.Key, t.First().AccountId, t.First().Date, t.Sum(l => l.AmountCents), t.First().MatchText))
            .Concat(records.Where(r => r.On < first).Select(r => new Recurring.Candidate(r.Id, r.Account, r.On, r.Cents, r.Text))).DistinctBy(c => c.Id)], match, answers.ContainsKey, CategoriesOf(older));
        // A payment of the weeks that looks like an item's under other words. It stays in them, and only what is said of it goes by this.
        var itemOf = InItsCategory([.. every.Where(i => i.Schedule.NextAfter(start.AddDays(-1)) is not null)], [.. lines.Where(l => l.Date <= last).GroupBy(l => l.TransactionId).Select(t => new Recurring.Candidate(t.Key, t.First().AccountId, t.First().Date, t.Sum(l => l.AmountCents), t.First().MatchText))],
            matched, times.ToHashSet(), CategoriesOf(lines)).ToDictionary(s => s.Id, s => every.First(i => i.Id == s.Item).Name);
        if (usual.Count > 0) records = [.. records.Where(r => !usual.Contains(r.Id))];
        older.RemoveAll(l => usual.Contains(l.TransactionId) || paired.Contains(l.TransactionId) || PaysItself(l));
        bool PaysItself(HistoryLine l) => l.AmountCents > 0 && (l.Kind is null or CategoryKind.Income) && ((earning.Contains(l.AccountId) && Says(l.Category, l.MatchText, "Interest"))
            || (dividends.Contains(l.AccountId) && Says(l.Category, l.MatchText, "Dividend", "Distribution")) || (taxed && IsTaxRefund(l.Category, l.MatchText)));
        var loose = suggested.Where(s => !paired.Contains(s.Out.Id)).DistinctBy(s => s.Out.Id).ToList();
        var unlinked = loose.Where(s => repaid.Contains(s.In.AccountId) && !matched.Contains(s.Out.Id)).Select(s => s.Out).ToList();
        var alike = loose.Select(s => s.Out.Id).ToHashSet();

        TellOutside();

        // A purchase is the spending of the budget it was for, so a payment that only pays that back is left out of the transfers.
        var sharing = known[0].Scheme.Sharing;
        var owing = await budgetLines.OwingAsync(known[0].Scheme, last, ct);

        // The first day of each account's records.
        var began = await db.Transactions.GroupBy(t => t.AccountId).Select(g => new { g.Key, First = g.Min(t => t.Date) }).ToDictionaryAsync(g => g.Key, g => g.First, ct);
        var sides = known.Select(budget =>
        {
            var weeks = budget.History!;
            var own = OwnOf(budget, lines.Where(l => l.Date >= weeks.From && l.Date <= weeks.To));
            var before = OwnOf(budget, older.Concat(lines.Where(l => l.Date < weeks.From)));
            var (came, went) = (own.Where(IsIncome).ToList(), own.Where(l => !IsIncome(l)).ToList());
            var averaged = Averaged(budget, went);
            return (Budget: budget, Came: came, Went: went, Earned: Split(budget, came, before.Where(IsIncome), moneyOut: false), Spent: Split(budget, averaged, Averaged(budget, before.Where(l => !IsIncome(l))), moneyOut: true),
                Planned: isOn && budget.HasEnvelopes ? Split(budget, [.. went.Where(l => !IsAveraged(budget, l))], before.Where(l => !IsIncome(l) && !IsAveraged(budget, l)), moneyOut: true) : []);
        }).ToList();
        // An answer about a transfer is on both its sides. Those that were linked later may differ, and then the side that the money left decides.
        var answeredBy = answers.ToDictionary(a => a.Key, a => a.Value);
        var answeredTwice = new HashSet<Guid>();
        var pairsOf = await PairsAsync();
        // One choice of how to go by the records, for all of the household's money.
        var all = sides.SelectMany(s => s.Earned.Concat(s.Spent)).Concat(pairsOf.Where(p => !IsWhole(p)).SelectMany(p => new[] { p.Forward, p.Backward }).OfType<Signals.PaymentFlow>()).ToList();
        var found = Signals.SignalFinder.Find(all, records, CautionOf(home), isOn, LeastOnceOf(home), answers: answeredBy.ToDictionary(a => a.Key, a => a.Value.Answer), readFrom: readFrom, hasSeasons: hasSeasons, planned: [.. sides.SelectMany(s => s.Planned)]);
        // By which they are and not by what is in them: two with nothing would be the same.
        var signals = all.Zip(found.Flows).ToDictionary(p => (object)p.First, p => p.Second, ReferenceEqualityComparer.Instance);
        var its = sides.Select(s => (s.Budget, s.Came, s.Went, Earned: Of(s.Earned), Spent: Of(s.Spent))).ToList();

        IReadOnlyList<AnsweredPayment> Answered() => AnsweredIn(all.Select(a => (signals[a], pairsOf.Where(o => ReferenceEquals(o.Forward, a) || ReferenceEquals(o.Backward, a)).Select(o => ((Guid, Guid)?)(o.One, o.Two)).FirstOrDefault())), answeredBy, answeredTwice);

        Average Of(IReadOnlyList<Signals.PaymentFlow> some) => new([.. some.Select(s => signals[s])]);

        List<HistoryLine> OwnOf(SpendingBudget budget, IEnumerable<HistoryLine> some) => [.. some.Where(l => l.Kind != CategoryKind.Income && sharing.BudgetByAccount.ContainsKey(l.AccountId)
            ? sharing.Resolve(l.AccountId, l.CategoryId, l.ForBudgetId, l.Date).Budget == budget.Scheme.Budget.Id : budget.Accounts.Contains(l.AccountId))];

        // What hasn't been sorted goes by its direction. A refund in a spending category is less spent.
        static bool IsIncome(HistoryLine l) => l.Kind == CategoryKind.Income || (l.Kind is null && l.AmountCents > 0);

        IReadOnlyList<HistoryLine> Averaged(SpendingBudget budget, IEnumerable<HistoryLine> went) =>
            [.. went.Where(l => IsAveraged(budget, l))];

        bool IsAveraged(SpendingBudget budget, HistoryLine l) => !budget.HasEnvelopes || (l.CategoryId is { } id && budget.Scheme.CanCoverCategory(id, start));

        IReadOnlyList<Signals.PaymentFlow> Split(SpendingBudget budget, IReadOnlyList<HistoryLine> now, IEnumerable<HistoryLine> before, bool moneyOut)
        {
            // With both turned off it is one average, as it was.
            if (!isOn && !hasSeasons) return [Flow(now, "", null)];
            var ever = now.Concat(before).ToLookup(l => l.CategoryId);
            return [.. ever.OrderBy(c => c.Key).Select(c => Flow(c, c.First().Category ?? "", $"{budget.Scheme.Budget.Id} {moneyOut}"))];

            // The lines of a split payment are one payment.
            Signals.PaymentFlow Flow(IEnumerable<HistoryLine> of, string name, string? group) =>
                new(name, moneyOut, [.. of.GroupBy(l => l.TransactionId).Select(g => new Payment(g.Key, g.First().AccountId, g.First().Date, g.Sum(l => l.AmountCents), g.First().MatchText))],
                    budget.History!, budget.Since ?? budget.History!.From, Group: group, Began: began, Ended: balances.Often.Ends);
        }

        foreach (var (budget, came, went, comes, goes) in its)
        {
            var (weeks, main) = (budget.History!, budget.Main!.Value);
            var (comesBy, goesBy) = (MissingDays.Of(weeks, CountedIn(comes, 1), balances.Often.Ends), MissingDays.Of(weeks, CountedIn(goes, -1), balances.Often.Ends));
            var (income, spent) = (comes.For(weeks) + comesBy.AddedCents, -goes.For(weeks) + Added(goes, goesBy));
            spentFrom[budget.Scheme.Budget.Id] = [.. went.Select(l => (l.AccountId, l.Date, -l.AmountCents, false))];
            LeaveOut(comes, ForecastGapKind.OneOffIncomeLeftOut, "income");
            LeaveOut(goes, ForecastGapKind.OneOffSpendingLeftOut, "a bill");

            // What the stretching adds to one that is evened out over the year is evened out too, and to one that goes by the last year it is as little as those weeks are of a year.
            long Added(Average of, Covered by) => by.AddedCents == 0 || of.Months is null ? by.AddedCents : of.Flows.Sum(f => MissingDays.Added(weeks, CountedOf(f, -1), balances.Ends, by.Stretched) is var added
                && f.Season is { } season ? season.IsByLastYear(f.Goes, weeks.Count) ? Rates.Portion(added, weeks.Count, 52) : Rates.Portion(added, 10_000, season.Lately) : added);

            void Missing(Covered of, long average, bool moneyOut, IReadOnlyList<int>? months = null)
            {
                filled.Moved.UnionWith(of.Moved);
                var lacks = MissingDays.Lacking(average, of, balances.Often.Old, main, moneyOut);
                AddMissing(budget, months is null ? lacks : lacks.ToDictionary(l => l.Key, l => MissingDays.InMonths(l.Value, balances.Old[l.Key], start, months)), moneyOut, start, flows, filled);
                var notYet = MissingDays.Lacking(average, of, balances.Lately, main, moneyOut).Sum(l => months is null ? l.Value : MissingDays.InMonths(l.Value, balances.Lately[l.Key], start, months));
                filled.NotYetCents += moneyOut ? -notYet : notYet;
            }

            List<(Guid Account, DateOnly On, long Cents, bool ForAll)> CountedIn(Average of, int sign) => [.. of.Flows.SelectMany(f => CountedOf(f, sign))];

            IEnumerable<(Guid Account, DateOnly On, long Cents, bool ForAll)> CountedOf(Signals.FlowSignal f, int sign) => f.Flow.Payments.Where(p => p.On >= weeks.From && p.On <= weeks.To)
                .Select(p => (p.Account, p.On, Cents: sign * f.Goes.Counted.GetValueOrDefault(p.Id), ForAll: f.Goes.Counted.GetValueOrDefault(p.Id) != p.Cents)).Where(p => p.Cents != 0);

            // Their weeks without records aren't weeks without money.
            string Ends(Covered of) => string.Concat(of.Stretched.Select(a => $"{open[a].Name}'s records end on {Date(balances.Ends[a])}, so its weeks after that aren't counted. "));

            void LeaveOut(Average of, ForecastGapKind kind, string recurring)
            {
                if (of.Once.Count == 0) return;
                var theirs = of.LeftOut.Where(l => itemOf.ContainsKey(l.Id)).Select(l => (l.Cents, Item: itemOf[l.Id])).ToList();
                var unusual = of.LeftOut.Where(l => l.Why == Signals.LeftOutFor.UnusualForItsFlow && !itemOf.ContainsKey(l.Id)).Select(l => l.Cents).ToList();
                var far = of.Once.ToList();
                foreach (var one in unusual.Concat(theirs.Select(t => t.Cents))) far.Remove(one);
                gaps.Add(new(kind, budget.Name, LeftOutText(far, unusual, theirs, Date(weeks.From), recurring), main) { OneOffs = of.LeftOut });
            }

            // What the average doesn't show by itself.
            string Unsure(Average of) => (of.Seldom.Count == 0 ? "" : (of.Seldom.Count == 1 ? $"One payment of {Web.MoneyText.Format(of.Seldom[0])} counts for less than it was, as nothing like it came" : $"{of.Seldom.Count} payments, {Web.MoneyText.Format(of.Seldom.Sum())} in all, count for less than they were, as nothing like them came")
                + " for a long time before: they go by how often they came. If one comes regularly now, add it as a recurring item. ")
                + Short(of.Unsure);

            // The parts of a split payment are one. Whoever paid it knows what the records don't, so that is asked for before older files are.
            static string Short(IReadOnlyList<LargeOnce> unsure)
            {
                var (count, all) = (unsure.DistinctBy(u => u.Id).Count(), Web.MoneyText.Format(unsure.Sum(u => u.Cents)));
                return count == 0 ? "" : (count == 1 ? $"One payment of {all} in it is" : $"{count} payments in it, {all} in all, are") + " far bigger than the rest and taken to go on, as the records are too short to tell. Say whether "
                    + (count == 1 ? "it was a one-off" : "each was a one-off") + ", or import older files. ";
            }

            // Which of it isn't the average of these weeks.
            string ByYear(Average of) => ByYearText([.. of.Flows.Where(f => f.Season?.IsByLastYear(f.Goes, weeks.Count) == true && f.For(52) != 0).OrderBy(f => f.For(52)).ThenBy(f => f.Flow.Name, StringComparer.Ordinal)
                .Select(f => (f.Flow.Name, f.Season!.HasTurned))]);

            // The weeks can have been dear or cheap ones, so what is told is evened out over the year.
            string ByMonth(Average of, long weekly)
            {
                if (of.Months is not { } months) return "";
                var most = months.Index().MaxBy(m => m.Item);
                var dear = of.Dear;
                return $"Some months are dearer than others in each of the last {of.Years} years, so this is what a usual week of the year comes to, and each month has its part: the most is {Web.MoneyText.Format(Rates.Portion(weekly, most.Item, 10_000))} a week in {Month(most.Index + 1)}. "
                    + string.Concat(dear.Take(MostDearTold).Select(d => $"{(d.Category.Length > 0 ? d.Category : "What has no category")}: {Month(d.Season.Past[0].Month)} was {string.Join(" and ", d.Season.Past.Select(p => $"{Web.MoneyText.Format(p.Cents)} in {p.Year}"))}, and a usual month is {Web.MoneyText.Format(d.Season.UsualCents)}. "))
                    + (dear.Count - MostDearTold) switch { <= 0 => "", 1 => "One more category has dear months. ", var more => $"{more} more categories have dear months. " };

                static string Month(int month) => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month);
            }

            if (!budget.HasEnvelopes)
            {
                var average = weeks.Average(spent, moneyOut: true);
                if (average > 0)
                {
                    spending.Add(new(budget.Scheme.Budget.Id, "Everyday spending", main, average, Months: goes.Months));
                    Missing(goesBy, average, moneyOut: true, goes.Months);
                }

                var twice = unlinked.Count(t => budget.Accounts.Contains(t.AccountId) && t.Date >= weeks.From && t.Date <= weeks.To);
                var taken = pairs.Count(p => budget.Accounts.Contains(p.Out.AccountId) && p.Out.Date >= weeks.From && p.Out.Date <= weeks.To);
                gaps.Add(new(ForecastGapKind.SpendingFromHistory, budget.Name,
                    $"Spending is the average of these weeks, rising with inflation, without transfers and recurring items{ByYear(goes)}. " + twice switch
                    {
                        0 => "",
                        1 => "One loan or card repayment in it isn't linked as a transfer, so it is counted twice. Link it under Transfers. ",
                        _ => $"{twice} loan or card repayments in it aren't linked as transfers, so they are counted twice. Link them under Transfers. ",
                    } + taken switch
                    {
                        0 => "",
                        1 => "One payment that looks like a transfer to your own account is taken as one, so it isn't in this. Check it under Transfers. ",
                        _ => $"{taken} payments that look like transfers to your own accounts are taken as that, so they aren't in this. Check them under Transfers. ",
                    } + Ends(goesBy) + Unsure(goes) + ByMonth(goes, average) + "Set up envelopes to use your own plan instead.",
                    main, WeeklyCents: average, Over: weeks, TransferSuggestions: twice + taken) { Unsure = goes.Unsure });
            }

            else
            {
                spends.UnionWith(came.Concat(went).Where(l => l.CategoryId is not null).GroupBy(l => budget.Scheme.OfCategory(l.CategoryId, start).EnvelopeId)
                    .Where(g => g.Key is not null && g.Sum(l => l.AmountCents) < 0).Select(g => g.Key!.Value));
                var average = weeks.Average(spent, moneyOut: true);
                // What has no category yet may be in an envelope already, or be a transfer that isn't linked, so it is only told.
                var unknown = went.Where(l => l.Kind is null && l.AmountCents < 0).ToList();
                var unsorted = weeks.Average(unknown.Sum(l => -l.AmountCents), moneyOut: true);
                if (average > 0)
                {
                    spending.Add(new(budget.Scheme.Budget.Id, "Spending outside the envelopes", main, average, Months: goes.Months));
                    Missing(goesBy, average, moneyOut: true, goes.Months);
                    gaps.Add(new(ForecastGapKind.SpendingOutsideEnvelopes, budget.Name,
                        $"This is spent in categories that no envelope covers, besides what the envelopes have. It is the average of these weeks, rising with inflation{ByYear(goes)}. " + Ends(goesBy) + Unsure(goes) + ByMonth(goes, average) + "Give the categories an envelope to use your own plan instead.",
                        main, WeeklyCents: average, Over: weeks) { Unsure = goes.Unsure });
                }

                if (unsorted > 0)
                {
                    var maybe = unknown.Count(l => alike.Contains(l.TransactionId));
                    gaps.Add(new(ForecastGapKind.UnsortedSpending, budget.Name,
                        "This has no category yet, so it isn't in the forecast: an envelope may cover it already. If it is other spending, there will be less money than this shows. " + maybe switch
                        {
                            0 => "Sort it to be sure.",
                            1 => "One of the payments may be a transfer to your own account: confirm it under Transfers, and sort the rest.",
                            _ => $"{maybe} of the payments may be transfers to your own accounts: confirm them under Transfers, and sort the rest.",
                        }, main, WeeklyCents: unsorted, Over: weeks, TransferSuggestions: maybe));
                }
            }

            var recurring = items.Where(i => i.Kind == RecurringKind.Income && budget.Accounts.Contains(i.AccountId) && i.Schedule.NextAfter(start.AddDays(-1)) is not null).ToList();
            if (recurring.Count > 0)
            {
                // The items pay theirs. One that wasn't recognised may be in here under other words, so it comes off.
                var theirs = recurring.Sum(i => TheirsIn(i, weeks, [.. came.Where(l => l.AccountId == i.AccountId && l.AmountCents > 0).GroupBy(l => l.TransactionId).Select(g => (g.First().Date, g.Sum(l => l.AmountCents), comes.Counted(g.Key)))]));
                var other = Math.Max(0, weeks.Average(income - theirs, moneyOut: false));
                // What they stood for at another amount or on another account is out already. Who has the new amount to look at is told there.
                var elsewhere = recurring.Where(i => !changed.Contains(i.Id)).SelectMany(i => stood[i.Id]).Where(s => s.On >= weeks.From && s.On <= weeks.To).Sum(s => s.Cents);
                if (other == 0 && theirs == 0 && elsewhere == 0) continue;
                if (other > 0) flows.Add(new(budget.Scheme.Budget.Id, "Other money in", FlowKind.Income, main, null, other, weekly, Indexation.Inflation));
                Missing(comesBy, other, moneyOut: false);
                var guessed = theirs + elsewhere == 0 ? "" : $"{Web.MoneyText.Format(theirs + elsewhere)} that came in these weeks looks like your recurring income {(elsewhere == 0 ? "under other words" : theirs == 0 ? "at another amount or in another account" : "under other words, at another amount or in another account")}, so it isn't counted besides it. If it was someone else's money, add that as recurring income too. ";
                if (other == 0)
                {
                    gaps.Add(new(ForecastGapKind.OtherIncomeFromHistory, budget.Name, (guessed + Ends(comesBy) + Unsure(comes)).TrimEnd(), main) { Unsure = comes.Unsure });
                    continue;
                }

                gaps.Add(new(ForecastGapKind.OtherIncomeFromHistory, budget.Name,
                    "This comes in besides the recurring income, such as what someone pays in from an account that isn't here. It is the average of these weeks, rising with inflation. "
                    + guessed + Ends(comesBy) + Unsure(comes) + "Add what comes regularly as recurring income to use your own plan instead.",
                    main, WeeklyCents: other, Over: weeks) { Unsure = comes.Unsure });
                continue;
            }

            if (weeks.Average(income, moneyOut: false) is not (> 0 and var earned)) continue;
            flows.Add(new(budget.Scheme.Budget.Id, "Recent income", FlowKind.Income, main, null, earned, weekly, Indexation.Wages));
            Missing(comesBy, earned, moneyOut: false);
            gaps.Add(new(ForecastGapKind.IncomeFromHistory, budget.Name,
                "Income is the average of these weeks, taken to be after tax and to rise with wages. " + Ends(comesBy) + Unsure(comes) + "Add each regular pay, with its amount before tax, so that tax and super can be worked out.",
                main, WeeklyCents: earned, Over: weeks) { Unsure = comes.Unsure });
        }

        AddTransfers();
        return (flows, spending, covered, spends, isOn ? Judged.Of(found) : null, Answered(), spentFrom, filled, LikelyOf());

        LikelyRange? LikelyOf()
        {
            if (!isOn) return null;
            // Without records nothing says how far what the envelopes pay for strays.
            if (budgets.Where(b => b is { HasEnvelopes: true, History: null }).Select(b => b.Name).ToList() is { Count: > 0 } none) return new(null, start, LikelyRangeWait.FirstRecords, none);
            if (found.Likely is not { } likely) return null;
            if (likely.Halves is null) return new(null, start, LikelyRangeWait.LongerRecords, [.. known.Where(b => likely.Short.Contains(b.Since ?? b.History!.From)).Select(b => b.Name)]);
            // What was spent since the records end is as unknown as what is still to come, so the width counts from there.
            var after = (balances.Of.Where(r => r.Value.Latest is not null && ForecastRunner.IsAtHand(open[r.Key].Kind)).Max(r => (DateOnly?)balances.Through(r.Key)) ?? start.AddDays(-1)).AddDays(1);
            // One that is taken to be used no more is here however seldom it was used.
            var ends = balances.Ends.Where(e => balances.Often.Ends.ContainsKey(e.Key) || balances.Old.GetValueOrDefault(e.Key, 1) == 0).ToDictionary();
            var shares = Signals.Likely.Shares(sides.Select(s => (s.Budget.History!, s.Earned.Concat(s.Spent).Concat(s.Planned).SelectMany(f => f.Payments))), open.ContainsKey, ends, balances.Through, start);
            var through = Signals.Likely.Through(shares);
            IReadOnlyList<Guid> thin = [];
            if (through is { } oldest && oldest.On.AddDays(1) <= after) (after, thin) = (oldest.On.AddDays(1), oldest.Thin);
            // Nothing is filled in for so many days, so the line itself is off.
            return thin.Count > 0 || start.DayNumber - after.DayNumber > MissingDays.Most
                ? new(null, start, LikelyRangeWait.NewerRecords, [.. (thin.Count > 0 ? thin : Signals.Likely.MostFirst(shares.Where(a => a.IsUnused))).Select(a => open.GetValueOrDefault(a)?.Name).OfType<string>()])
                : new(likely, after, LikelyRangeWait.Unspecified, []) { Shares = shares };
        }

        static bool Says(string? category, string text, params string[] words) => words.Any(w => (category ?? text).Contains(w, StringComparison.OrdinalIgnoreCase));

        static bool IsTaxRefund(string? category, string text) => Says(category, text, "Tax refund", "Taxation office") || (category is null && text.Split(' ')[0] == "ATO");

        // It may have been entered since, so its dates go back past the first.
        long TheirsIn(RecurringItemEntity item, Weeks weeks, IReadOnlyCollection<(DateOnly On, long Cents, long Counted)> others)
        {
            var from = open.GetValueOrDefault(item.AccountId)?.OpeningDate is { } opened && opened > weeks.From ? opened : weeks.From;
            var due = item.Schedule.BackTo(from).Concat(item.Schedule.Between(from, weeks.To)).Where(d => d <= weeks.To);
            return RecentPayments.Unrecognised(due, times.Where(t => t.Item == item.Id).Select(t => t.On).OfType<DateOnly>(), Math.Abs(item.AmountNext(start).AmountCents), others, match);
        }

        // Only for those that go on.
        HashSet<Guid> TellChanged()
        {
            var told = new HashSet<Guid>();
            foreach (var item in items.Where(i => i.Schedule.NextAfter(start.AddDays(-1)) is not null))
            {
                if (NowComesTo(item, stood[item.Id], times.Where(t => t.Item == item.Id).Select(t => t.On).OfType<DateOnly>(), start) is not { } now) continue;
                var (was, says) = (Web.MoneyText.Format(Math.Abs(now.Latest.Cents)), Web.MoneyText.Format(Math.Abs(item.AmountNext(start).AmountCents)));
                gaps.Add(new(ForecastGapKind.ItemAmountChanged, item.Name, $"The last {now.Times} were {was}; this item says {says}, and the forecast goes on with that."
                    + (item.Kind == RecurringKind.Income ? " If it was someone else's money, add that as recurring income too." : ""), item.AccountId, item.Id) { LatestId = now.Latest.Id });
                told.Add(item.Id);
            }

            return told;
        }

        // An account to save in has no spending, and what comes in from outside isn't a transfer either, so nothing else would say it.
        void TellOutside()
        {
            foreach (var into in lines.Where(l => l.AmountCents > 0 && open.GetValueOrDefault(l.AccountId)?.Kind is AccountKind.Savings or AccountKind.Offset && !known[0].Scheme.Sharing.BudgetByAccount.ContainsKey(l.AccountId)
                && !Says(l.Category, l.MatchText, "Interest")).GroupBy(l => l.AccountId).OrderBy(g => g.Key))
            {
                var weeks = new Weeks(first, last);
                if (weeks.Average(into.Sum(l => l.AmountCents), moneyOut: false) is not (>= 1_00 and var came)) continue;
                gaps.Add(new(ForecastGapKind.OutsideMoneyLeftOut, open[into.Key].Name,
                    "This came straight in from outside your accounts, and isn't in the forecast because no budget has this account. If it goes on, add it as recurring income paid into this account.", into.Key, WeeklyCents: came, Over: weeks));
            }
        }

        // What moved between each two accounts.
        async Task<IReadOnlyList<PairMoves>> PairsAsync()
        {
            var recurring = await OlderAsync(every, first, ct);
            // All there ever were, since one is only a one-off when nothing like it came before.
            var linked = from t in db.Transactions.AsNoTracking().Where(t => t.Date <= last && t.TransferId != null && t.AmountCents < 0)
                         join o in db.Transactions on t.TransferId equals o.TransferId
                         where o.Id != t.Id && o.AccountId != t.AccountId
                         select new { t.Id, OtherId = o.Id, t.Date, From = t.AccountId, To = o.AccountId, Cents = -t.AmountCents };
            // What was marked on both accounts moved once. The two are put together before the weeks are cut, or a side at the edge would count alone.
            var marked = Until(await BudgetLines.MarkedMovesAsync(db.Transactions, Transactions.TransferRules.Of(home), ct), last).Where(m => !matched.Overlaps(IdsOf(m.Move)) && !recurring.Overlaps(IdsOf(m.Move))).ToList();
            var sidesOf = marked.ToLookup(m => m.Id, m => m.Move);
            var chosen = await db.Transactions.Where(t => (t.TransferId != null || t.TransferAccountId != null) && (t.ForBudgetId != null || t.SettledFor != null))
                .Select(t => new { t.Id, For = t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId }).ToDictionaryAsync(t => t.Id, t => t.For, ct);
            var moves = (await linked.ToListAsync(ct)).Where(m => !matched.Contains(m.Id) && !matched.Contains(m.OtherId) && !recurring.Contains(m.Id) && !recurring.Contains(m.OtherId)).Select(m => (m.Date, Cents: m.Cents - owing.PaidBack(m.Id), Ends: Whose(m.From, m.To, m.Date, [m.Id, m.OtherId]), Id: Said([m.Id, m.OtherId])))
                .Concat(marked.Select(m => (Date: m.On, m.Move.Cents, Ends: Whose(m.Move.From, m.Move.To, m.Move.On, IdsOf(m.Move)), Id: Said([m.Id, .. sidesOf[m.Id].SelectMany(IdsOf)], areApart: true))))
                .Concat(pairs.Where(p => p.Out.Date <= last).Select(p => (p.Out.Date, Cents: -p.Out.AmountCents, Ends: Whose(p.Out.AccountId, p.In.AccountId, p.Out.Date, []), Id: Said([p.Out.Id, p.In.Id], areApart: true)))).Select(m => (m.Date, m.Cents, m.Ends.From, m.Ends.To, m.Id)).Where(m => Has(m.From) && Has(m.To)).ToList();
            // What those paid back is taken off apart, since one can have reached accounts of several budgets. A crossing goes by the same transaction as its move. One with an account that is
            // closed was left out above, and so is what it paid back.
            var back = owing.Crossings.Where(c => c.PaidBack > 0).SelectMany(c => marked.Where(m => m.Id == c.Crossing.Id && sharing.BudgetByAccount.GetValueOrDefault(m.Move.To) == c.Crossing.To).Take(1)
                .Where(m => Has(m.Move.From) && Has(m.Move.To)).Select(m => (Date: m.On, Cents: -c.PaidBack, From: At(m.Move.From), To: At(m.Move.To), m.Id))).ToList();
            // Money from outside the budgets for a card goes to the budget it is for, which pays its own purchases here, or to whoever's money paid it for that one.
            (Guid From, Guid To) Whose(Guid from, Guid to, DateOnly on, IEnumerable<Guid> ids)
            {
                var (goes, comes) = (sharing.BudgetByAccount.ContainsKey(from), sharing.BudgetByAccount.ContainsKey(to));
                if (goes == comes) return (from, to);
                var (own, outside) = goes ? (from, to) : (to, from);
                var (budget, funder) = sharing.ResolveOutside(own, ids.Select(id => chosen.GetValueOrDefault(id)).FirstOrDefault(f => f is not null), on, outside);
                if (budget == sharing.BudgetByAccount[own]) return (from, to);
                var main = budgets.FirstOrDefault(b => b.Scheme.Budget.Id == (funder ?? budget))?.Main ?? own;
                return goes ? (main, to) : (from, main);
            }

            // It goes by the first of them, and so does what was said of any.
            Guid Said(Guid[] sides, bool areApart = false)
            {
                Guid[] said = [.. sides.Where(answers.ContainsKey).Distinct()];
                if (said.Length > 0 && said[0] != sides[0]) answeredBy[sides[0]] = answers[said[0]];
                if (areApart && said.Length > 1) answeredTwice.Add(sides[0]);
                return sides[0];
            }

            static IEnumerable<Guid> IdsOf(MarkedMove m) => m.Arrived.Select(a => a.Side.Id).Concat(m.Left is null ? [] : [m.Left.Id]);
            return [.. moves.Select(m => (m.Date, m.Cents, From: At(m.From), To: At(m.To), m.Id)).Concat(back).Where(m => m.From != m.To).GroupBy(m => Pair(m.From, m.To)).OrderBy(p => p.Key).Select(pair =>
            {
                var (one, two) = pair.Key;
                var moved = pair.ToList();
                // A loan's terms say what repays it, and a card's pay all it needs.
                if (new[] { one, two }.Any(a => byLoan.ContainsKey(a) || repaid.Contains(a)) || known.FirstOrDefault(b => b.Main == one || b.Main == two) is not { History: { } weeks }) return new PairMoves(one, two, moved, null, null);
                var both = new[] { one, two }.Where(began.ContainsKey).Select(a => began[a]).DefaultIfEmpty(weeks.From).Max();
                return new(one, two, moved, Flow(one, two), Flow(two, one));

                // What one paid back comes off that one, or it would be left when the transfer is left out.
                Signals.PaymentFlow Flow(Guid from, Guid to) => new("", false, OneWay(from, moved), weeks, both, IsTransfer: true, AtHand: AtHand(to) - AtHand(from));
            })];
        }

        // A loan without terms goes on by its own records, which have the one-off, so what pays it must have it too.
        bool IsWhole(PairMoves pair) => still.Contains(pair.One) || still.Contains(pair.Two);

        // Everything a budget earns and spends is on its main account, so its transfers are too.
        Guid At(Guid account) => MainOf(account, budgets) ?? account;
        static (Guid, Guid) Pair(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
        int AtHand(Guid account) => open.TryGetValue(account, out var its) && !outside.ContainsKey(account) && ForecastRunner.IsAtHand(its.Kind) ? 1 : 0;

        bool Has(Guid account) => open.ContainsKey(account) || outside.ContainsKey(account);

        void AddTransfers()
        {
            // These are in the forecast by themselves, so only what moved besides them is averaged.
            var planned = every.Where(i => i.OtherAccountId is { } other && Has(i.AccountId) && Has(other) && i.Schedule.NextAfter(start.AddDays(-1)) is not null)
                .Select(i => (Item: i, From: At(TermRepayments.From(i, start)), To: At(TermRepayments.To(i, start)!.Value))).ToLookup(i => Pair(i.From, i.To));

            foreach (var pair in pairsOf)
            {
                var (one, two) = (pair.One, pair.Two);
                if (byLoan.ContainsKey(one) || byLoan.ContainsKey(two))
                {
                    TellRepaid(byLoan.ContainsKey(two) ? two : one, byLoan.ContainsKey(two) ? one : two, pair.Moves);
                    continue;
                }

                // A card's terms pay all it needs.
                if (repaid.Contains(one) || repaid.Contains(two)) continue;
                var budget = known.FirstOrDefault(b => b.Main == one || b.Main == two);
                if (budget is null || pair.Forward is not { } goesOne || pair.Backward is not { } goesTwo) continue;
                var weeks = budget.History!;
                var (forward, backward) = (Moved(goesOne), Moved(goesTwo));
                var net = RecentPayments.NetMoved(forward.For(weeks), backward.For(weeks), TheirsFor(one), TheirsFor(two));
                // An assistant gets no sentence that is about single transfers.
                string ByYear() => reading.ForAssistant || !(forward.IsByYear || backward.IsByYear) ? ""
                    : $", except that large {(IsSaved(forward.IsByYear ? one : two) ? "withdrawals" : "transfers")} are counted as often as they came {(weeks.To.DayNumber - goesOne.Since.DayNumber + 1 < RecentPayments.DaysOfYear ? "since your records began" : "in the last year")}";
                bool IsSaved(Guid account) => open.GetValueOrDefault(account)?.Kind is AccountKind.Savings or AccountKind.Offset;
                Average Moved(Signals.PaymentFlow of)
                {
                    return IsWhole(pair) ? new([Whole(of)]) : Of([of]);
                }

                long TheirsFor(Guid from) => planned[(one, two)].Where(p => p.From == from).Sum(p => TheirsIn(p.Item, weeks,
                    [.. (from == one ? goesOne : goesTwo).Payments.Where(m => m.On >= weeks.From && m.On <= weeks.To && m.Cents > 0).Select(m => (m.On, m.Cents, (from == one ? forward : backward).Counted(m.Id)))]));
                LeftOut(forward, one, two);
                LeftOut(backward, two, one);
                var (from, to) = net >= 0 ? (one, two) : (two, one);
                // Where one account's records go on they show what moved, so only weeks that neither has are left out.
                var ends = new[] { one, two }.Where(open.ContainsKey).Select(a => balances.Ends.TryGetValue(a, out var end) ? end : weeks.To).DefaultIfEmpty(weeks.To).Max();
                var full = MissingDays.Full(weeks, ends);
                var isShort = full < weeks.Count && full >= MissingDays.LeastWeeks;
                if (isShort) net = Rates.Portion(net, weeks.Count, full);
                var average = weeks.Average(Math.Abs(net), moneyOut: true);
                IReadOnlyList<LargeOnce> unsure = [.. forward.Unsure.Concat(backward.Unsure).OrderBy(u => u.On)];
                // An envelope that covers it has it in its own amount.
                if (budgets.FirstOrDefault(b => b.HasEnvelopes && b.Main == from && b.Scheme.OfTransfer(to, false, start) is { Kind: LineKind.Envelope }) is { } covering)
                {
                    covered[(covering.Scheme.Budget.Id, to)] = average;
                    continue;
                }

                if (outside.ContainsKey(from) || outside.ContainsKey(to))
                {
                    if (average == 0) continue;
                    var comes = outside.TryGetValue(from, out var name);
                    name ??= outside[to];
                    flows.Add(new(Between(one, two), $"Transfers {(comes ? "from" : "to")} {name}", comes ? FlowKind.Income : FlowKind.Bill, comes ? to : from, null, average, weekly));
                    AddMissingBetween(Between(one, two), $"Transfers {(comes ? "from" : "to")} {name}", from, to, average, balances, start, flows, filled);
                    gaps.Add(new(ForecastGapKind.TransfersFromHistory, name,
                        $"{name} has no transactions here, so what {(comes ? "comes from" : "goes to")} it is taken as money {(comes ? "from" : "to")} outside: the average of these weeks{(planned[(one, two)].Any() ? ", besides the recurring transfers" : "")}{ByYear()}. It stays the same while spending and pay grow. " + Early(unsure)
                        + "Import that account's transactions to forecast it too.", comes ? to : from, WeeklyCents: average, Over: weeks) { Unsure = unsure });
                    continue;
                }

                var flow = new Flow(Between(one, two), $"Transfers to {open[to].Name}", FlowKind.Transfer, from, to, average, weekly);
                if (average == 0 || Standing(flow, still, paidDown, budgets) is not { } kept) continue;
                flows.Add(kept);
                AddMissingBetween(flow.Id, flow.Name, from, to, average, balances, start, flows, filled);
                gaps.Add(new(ForecastGapKind.TransfersFromHistory, open[to].Name,
                    $"Transfers from {open[from].Name}{(planned[(one, two)].Any() ? " besides the recurring ones" : "")} are the average of these weeks{ByYear()}. They stay the same while spending and pay grow. {(isShort ? $"No records of them go past {Date(ends)}, so the weeks after that aren't counted. " : "")}{Early(unsure)}Add a recurring transfer to use your own plan instead.", to, WeeklyCents: average, Over: weeks) { Unsure = unsure });
            }

            static string Early(IReadOnlyList<LargeOnce> unsure) => unsure.Count == 0 ? ""
                : $"{Web.MoneyText.Format(unsure.Sum(u => u.Cents))} of it moved in the first two months of the records, too soon to tell a one-off from a regular transfer. It is taken to go on: say whether {(unsure.Count == 1 ? "it" : "each")} was a one-off. ";

            void LeftOut(Average of, Guid from, Guid to)
            {
                var once = of.Once;
                if (once.Count == 0) return;
                var (source, target, all, isOne) = (NameOf(from), NameOf(to), Web.MoneyText.Format(once.Sum()), once.Count == 1);
                gaps.Add(new(ForecastGapKind.OneOffTransferLeftOut, target,
                    (isOne ? $"{all} moved from {source} to {target}, and nothing like it ever did before. The forecast doesn't repeat it. " : $"{once.Count} transfers from {source} to {target}, {all} in all, came together and nothing like them ever did before. The forecast doesn't repeat them. ")
                    + $"What was bought with {(isOne ? "it" : "them")} may still be in the average of your spending. If {(isOne ? "it" : "one")} will come again, add it as a recurring transfer.", open.ContainsKey(to) ? to : from) { OneOffs = of.LeftOut });
                string NameOf(Guid account) => open.TryGetValue(account, out var here) ? here.Name : outside[account];
            }

            // The terms and the recurring transfers repay a loan. What else was paid into it by hand is only told, since nothing says that it goes on.
            void TellRepaid(Guid loan, Guid other, IReadOnlyList<(DateOnly Date, long Cents, Guid From, Guid To, Guid Id)> moved)
            {
                if (known.FirstOrDefault(b => b.Main == other) is not { History: { } weeks }) return;
                var within = moved.Where(m => m.To == loan && m.Date >= weeks.From && m.Date <= weeks.To).ToList();
                var repaid = byLoan[loan];
                // One due just outside the weeks may have been made in them.
                var (from, to) = (weeks.From.AddDays(-match.DaysAfter), weeks.To.AddDays(match.DaysBefore));
                var dates = repaid.Repayments.BackTo(from).Concat(repaid.Repayments.Between(from, to)).Where(d => d <= to).Distinct().ToList();
                var inside = dates.Count(d => d >= weeks.From && d <= weeks.To);
                var times = inside + (dates.Count > inside ? 1 : 0);
                var own = repaid.Repayments.PerYear == 0 ? 0 : Math.Max(0, repaid.TermsCents - repaid.RecurringCents) / repaid.Repayments.PerYear * times;
                var theirs = planned[Pair(loan, other)].Where(p => p.To == loan).Sum(p => TheirsIn(p.Item, weeks, [.. within.Select(m => (m.Date, m.Cents, m.Cents))]));
                if (weeks.Average(within.Sum(m => m.Cents) - own - theirs, moneyOut: false) is not (>= 1_00 and var besides)) return;
                gaps.Add(new(ForecastGapKind.RepaymentLeftOut, open[loan].Name,
                    $"This was paid from {open[other].Name} besides what its own terms and your recurring transfers repay, and isn't in the forecast. If it goes on, add it as a recurring transfer.", loan, WeeklyCents: besides, Over: weeks));
            }
        }
    }

    /// <summary>The category of each payment that has just one.</summary>
    private static Dictionary<Guid, Guid> CategoriesOf(IEnumerable<HistoryLine> lines) =>
        lines.GroupBy(l => l.TransactionId).Where(t => t.First().CategoryId is not null && t.All(l => l.CategoryId == t.First().CategoryId)).ToDictionary(t => t.Key, t => t.First().CategoryId!.Value);

    /// <summary>Why one-offs aren't repeated, and what to do when they should be.</summary>
    /// <param name="far">Those far bigger than all the rest, without a sign.</param>
    /// <param name="unusual">Those far bigger than their category usually has.</param>
    /// <param name="theirs">Those that look like a recurring item's, with its name. The item is in the forecast already, so there is nothing to add.</param>
    /// <param name="recurring">What another would be added as.</param>
    internal static string LeftOutText(IReadOnlyList<long> far, IReadOnlyList<long> unusual, IReadOnlyList<(long Cents, string Item)> theirs, string since, string recurring)
    {
        var all = Said(far, $"far bigger than the rest since {since}") + Said(unusual, "far more than is usual for the category")
            + (far.Count + unusual.Count is > 0 and var count ? $"If {(count == 1 ? "it" : "one")} will come again, add it as {recurring}. " : "")
            + string.Concat(theirs.Select(t => $"One payment of {Web.MoneyText.Format(t.Cents)} looks like {t.Item}, which is in the forecast by itself, so it isn't repeated. If it is that, change the item's words to the payment's. "));
        return all.TrimEnd();

        static string Said(IReadOnlyList<long> cents, string how)
        {
            if (cents.Count == 0) return "";
            var (sum, one) = (Web.MoneyText.Format(cents.Sum()), cents.Count == 1);
            return $"{(one ? $"One payment of {sum} is" : $"{cents.Count} payments, {sum} in all, are")} {how}, and nothing like {(one ? "it" : "them")} is in your records, so {(one ? "it isn't" : "they aren't")} repeated in the forecast. ";
        }
    }

    /// <summary>Which categories don't go by the average of the weeks, to follow what does. Empty when all do.</summary>
    /// <param name="its">By name, with whether something in it ended or began within the year.</param>
    internal static string ByYearText(IReadOnlyList<(string Name, bool HasTurned)> its)
    {
        return Of([.. its.Where(i => !i.HasTurned).Select(i => i.Name)], one => $" by the last twelve full months instead, as these weeks say too little of a year of {(one ? "it" : "them")}")
            + Of([.. its.Where(i => i.HasTurned).Select(i => i.Name)], _ => " by the last twelve full months instead, as if what ended or began in them had been so all year");

        static string Of(IReadOnlyList<string> names, Func<bool, string> how)
        {
            if (names.Count == 0) return "";
            List<string> told = [.. names.Take(MostByYearTold).Select(n => n.Length > 0 ? n : "what has no category"), .. names.Count > MostByYearTold ? [$"{names.Count - MostByYearTold} more"] : Array.Empty<string>()];
            var all = Web.AccountText.List(told);
            return $". {char.ToUpperInvariant(all[0])}{all[1..]} {(names.Count == 1 ? "goes" : "go")}{how(names.Count == 1)}";
        }
    }

    /// <summary>
    /// The transactions that recurring items stand for: those that paid one, and those like the ones that pay it, whatever their
    /// dates, or on its dates at another amount. An item is paid once a day at most, so of two alike on one day it stands for one. The other half of a transfer is
    /// left out with it, linked or not. Also the days that each item was paid.
    /// </summary>
    private async Task<(HashSet<Guid> Taken, IReadOnlyCollection<(Guid Item, DateOnly? On)> Times, ILookup<Guid, StoodFor> Stood)> RecurringAsync(IReadOnlyList<RecurringItemEntity> items, IReadOnlyCollection<Guid> open, DateOnly first, DateOnly last, CancellationToken ct)
    {
        if (items.Count == 0) return ([], [], Array.Empty<StoodFor>().ToLookup(s => s.Item));
        var match = occurrences.Match;
        var found = (await occurrences.BetweenAsync(first.AddDays(-match.Margin), last.AddDays(match.Margin), ct))
            .Where(o => o.Occurrence.TransactionId is not null).Select(o => (Item: o.Item.Id, On: o.Occurrence.PaidOn, Id: o.Occurrence.TransactionId!.Value)).ToList();
        var taken = found.Select(f => f.Id).ToHashSet();
        var had = found.Select(f => (f.Item, f.On)).ToHashSet();
        var (from, to) = (first.AddDays(-match.DaysBefore), last.AddDays(match.DaysAfter));
        var accounts = items.SelectMany(i => new[] { i.AccountId, i.OtherAccountId ?? i.AccountId }).Concat(open).Distinct().ToList();
        var rows = (await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to)
            .Select(t => new Recurring.Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct))
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToLookup(t => t.AccountId);
        foreach (var item in items.OrderBy(i => i.Id))
        {
            foreach (var row in rows[item.AccountId])
            {
                if (Like(item, row, match) && !taken.Contains(row.Id) && had.Add((item.Id, row.Date))) taken.Add(row.Id);
            }

            if (item.OtherAccountId is not { } other) continue;
            foreach (var row in rows[item.AccountId].Where(r => taken.Contains(r.Id) && Like(item, r, match)))
            {
                var half = rows[other].Where(r => r.AmountCents == -row.AmountCents && !taken.Contains(r.Id) && Math.Abs(r.Date.DayNumber - row.Date.DayNumber) <= match.DaysApart)
                    .MinBy(r => Math.Abs(r.Date.DayNumber - row.Date.DayNumber));
                if (half is not null) taken.Add(half.Id);
            }
        }

        // One that someone answered about counts as they said.
        var answered = (await db.PaymentAnswers.AsNoTracking().Select(a => a.TransactionId).ToListAsync(ct)).ToHashSet();
        return (taken, had, StandFor(items, [.. rows.SelectMany(r => r).Where(r => !answered.Contains(r.Id))], taken, had, last, match).ToLookup(s => s.Item));
    }

    /// <summary>What items stand for besides the payments that are recognised, which <paramref name="taken"/> and <paramref name="had"/> then have too.</summary>
    private static List<StoodFor> StandFor(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<Recurring.Candidate> rows, HashSet<Guid> taken, HashSet<(Guid Item, DateOnly? On)> had, DateOnly last, PaymentMatch match)
    {
        var found = new List<StoodFor>();
        Take(AtAnotherAmount(items, rows, taken, had, last));
        Take(OnAnotherAccount(items, rows, taken, had, match));
        return found;

        void Take(IReadOnlyList<StoodFor> some)
        {
            found.AddRange(some);
            taken.UnionWith(some.Select(s => s.Id));
            had.UnionWith(some.Select(s => (s.Item, (DateOnly?)s.On)));
        }
    }

    /// <summary>What an item comes to now, when its latest payments were all another amount: the latest of them, and how many in a row were just that. One alone may have been an exception, and a bill that varies is hardly ever the same twice.</summary>
    /// <param name="stood">What the item stood for.</param>
    /// <param name="asPlanned">The days it was paid, those of <paramref name="stood"/> included.</param>
    internal static (StoodFor Latest, int Times)? NowComesTo(RecurringItemEntity item, IEnumerable<StoodFor> stood, IEnumerable<DateOnly> asPlanned, DateOnly start)
    {
        var its = stood.OrderByDescending(s => s.On).ThenBy(s => s.Id).ToList();
        if (its.Count == 0 || asPlanned.Any(d => d > its[0].On) || item.AmountNext(start) is not { Varies: false } now || now.AmountCents == its[0].Cents) return null;
        // Someone has said since what it is now.
        if (now.From > its[0].On) return null;
        var times = its.TakeWhile(s => s.Cents == its[0].Cents).Count();
        return times > 1 ? (its[0], times) : null;
    }

    // By the amount in force when it was paid, or on a date it could have been early or late for.
    internal static bool Like(RecurringItemEntity item, Recurring.Candidate row, PaymentMatch match) =>
        new[] { -match.DaysAfter, 0, match.DaysBefore }.Any(days => OccurrenceMatcher.Recognises(RecurringOccurrences.ToDue(item, row.Date.AddDays(days)), row, match));

    /// <summary>A payment that an item stands for without being recognised as its own: it has another amount, or is on another account.</summary>
    /// <param name="Due">Which of its dates it is for, and <paramref name="On"/> when it was paid.</param>
    internal sealed record StoodFor(Guid Item, DateOnly Due, DateOnly On, Guid Id, long Cents);

    /// <summary>
    /// The payments that an item stands for at an amount it no longer has, or doesn't have yet: a pay before a rise, or a bill that was entered at its new price. They have the item's words and
    /// come when it does, one for each time that nothing like it did, and no further from its amount than half (<see cref="PaymentMatch.IsAbout"/>). Of two items with the same words each has
    /// the one nearest to its amount, then to its day. Where other things are bought at the same place too, only an amount that keeps coming is a price (<see cref="Steady"/>). Transfers aren't
    /// among them: their words are often the same for every account, and what is left of them is compared with what was due.
    /// </summary>
    /// <param name="taken">Those that are an item's already.</param>
    /// <param name="had">The days that each item was paid.</param>
    /// <param name="last">The last day of the weeks. A date after it may be paid a few days early, and no more.</param>
    internal static IReadOnlyList<StoodFor> AtAnotherAmount(IReadOnlyList<RecurringItemEntity> items, IReadOnlyCollection<Recurring.Candidate> rows, IReadOnlySet<Guid> taken,
        IReadOnlySet<(Guid Item, DateOnly? On)> had, DateOnly? last = null)
    {
        var (free, paid) = (rows.Where(r => !taken.Contains(r.Id)).ToLookup(r => r.AccountId), had.Where(h => h.On is not null).ToLookup(h => h.Item, h => h.On!.Value.DayNumber));
        var pairs = new List<(RecurringItemEntity Item, DateOnly Due, Recurring.Candidate Row, int Days, long Off)>();
        foreach (var item in items.Where(i => i.Kind != RecurringKind.Transfer && i.Schedule.PerYear > 0 && i.MatchText.Length > 0))
        {
            var its = AboutAsMuch(item, free[item.AccountId]);
            if (its.Count == 0) continue;
            // Half the time between two, so a pay that has moved to another weekday or week is still there once each time.
            var reach = Math.Min(MostAway, 364 / item.Schedule.PerYear / 2);
            var (from, to) = (its.Min(r => r.Row.Date).AddDays(-reach), its.Max(r => r.Row.Date).AddDays(reach));
            List<DateOnly> dues = [.. item.Schedule.BackTo(from).Concat(item.Schedule.Between(from, to)).Where(d => d >= from && d <= to).Distinct().Order()];
            its = Steady(its, dues, [.. paid[item.Id]], reach, IsOften(item));
            var (byDay, days) = (its.ToLookup(r => r.Row.Date.DayNumber), paid[item.Id].ToHashSet());
            foreach (var due in dues)
            {
                var near = Enumerable.Range(due.DayNumber - reach, (2 * reach) + 1).ToList();
                if (!near.Any(days.Contains)) pairs.AddRange(near.SelectMany(d => byDay[d]).Select(r => (item, due, r.Row, Math.Abs(r.Row.Date.DayNumber - due.DayNumber), r.Off)));
            }
        }

        if (last is { } end)
        {
            // One of an amount that came for a date before too, such as a pay before the holidays, may be earlier than one that is like nothing.
            var known = pairs.Where(p => p.Due <= end).Select(p => (p.Item.Id, p.Row.AmountCents, p.Row.Date)).ToHashSet().ToLookup(p => (p.Id, p.AmountCents), p => p.Date);
            pairs.RemoveAll(p => p.Due > end && p.Due.DayNumber - p.Row.Date.DayNumber > (known[(p.Item.Id, p.Row.AmountCents)].Any(d => d != p.Row.Date) ? MostEarlyKnown : MostEarly));
        }

        return OneEach(pairs);
    }

    /// <summary>
    /// What was paid before for a bill that comes a few times a year, when it isn't recognised: the insurance was with another company, or the price has more than halved since. It is in the item's own
    /// category, on any account, near one of its dates that nothing else paid, and no further from its amount than a quarter; or with the item's words, between a third of it and three times. Only for what is
    /// before the recent weeks: without this the item and the time of year would both have the bill.
    /// </summary>
    /// <param name="categories">The category of each payment that has just one.</param>
    internal static IReadOnlyList<StoodFor> InItsCategory(IReadOnlyList<RecurringItemEntity> items, IReadOnlyCollection<Recurring.Candidate> rows, IReadOnlySet<Guid> taken,
        IReadOnlySet<(Guid Item, DateOnly? On)> had, IReadOnlyDictionary<Guid, Guid> categories)
    {
        if (rows.Count == 0) return [];
        var pairs = new List<(RecurringItemEntity Item, DateOnly Due, Recurring.Candidate Row, int Days, long Off)>();
        var (first, last) = (rows.Min(r => r.Date), rows.Max(r => r.Date));
        var free = rows.Where(r => !taken.Contains(r.Id) && categories.ContainsKey(r.Id)).ToLookup(r => categories[r.Id]);
        var paid = had.Where(h => h.On is not null).ToLookup(h => h.Item, h => h.On!.Value.DayNumber);
        foreach (var item in items.Where(i => i.Kind == RecurringKind.Bill && i.CategoryId is not null && i.Schedule.PerYear is >= 1 and <= 4))
        {
            var may = free[item.CategoryId!.Value].Select(r => (Row: r, Now: RecurringOccurrences.ToDue(item, r.Date).PlannedCents)).Where(r => IsAbout(item, r.Row, r.Now))
                .Select(r => (r.Row, Off: (long)((Int128)Math.Abs(r.Row.AmountCents - r.Now) * 10_000 / Math.Abs(r.Now)))).ToList();
            if (may.Count == 0) continue;
            var (from, to) = (first.AddDays(-MostAway), last.AddDays(MostAway));
            foreach (var due in item.Schedule.BackTo(from).Concat(item.Schedule.Between(from, to)).Where(d => d >= from && d <= to && !paid[item.Id].Any(p => Math.Abs(p - d.DayNumber) <= MostAway)).Distinct())
                pairs.AddRange(may.Select(r => (item, due, r.Row, Days: Math.Abs(r.Row.Date.DayNumber - due.DayNumber), r.Off)).Where(p => p.Days <= MostAway));
        }

        return OneEach(pairs);

        static bool IsAbout(RecurringItemEntity item, Recurring.Candidate row, long now)
        {
            if (now == 0 || Math.Sign(row.AmountCents) != Math.Sign(now)) return false;
            var (was, its) = ((Int128)Math.Abs(row.AmountCents), (Int128)Math.Abs(now));
            return Math.Abs(row.AmountCents - now) * (Int128)4 <= its || (item.MatchText.Length > 0 && row.MatchText.Contains(item.MatchText, StringComparison.Ordinal) && was * 3 >= its && was <= its * 3);
        }
    }

    /// <summary>
    /// The payments that an item stands for though they are on another account: a pay that goes to a new bank, or a bill that another card pays, while the item still has the old one. One for each
    /// date that nothing on its own account paid, with its words and up to half away from its amount. An account that had about as much while the item's own still had it has one of its own, such
    /// as the other half of a pay, and stands for none of these.
    /// </summary>
    /// <param name="taken">Those that are an item's already.</param>
    /// <param name="had">The days that each item was paid.</param>
    internal static IReadOnlyList<StoodFor> OnAnotherAccount(IReadOnlyList<RecurringItemEntity> items, IReadOnlyCollection<Recurring.Candidate> rows, IReadOnlySet<Guid> taken,
        IReadOnlySet<(Guid Item, DateOnly? On)> had, PaymentMatch match)
    {
        if (rows.Count == 0) return [];
        var pairs = new List<(RecurringItemEntity Item, DateOnly Due, Recurring.Candidate Row, int Days, long Off)>();
        var (first, last) = (rows.Min(r => r.Date), rows.Max(r => r.Date));
        var paid = had.Where(h => h.On is not null).ToLookup(h => h.Item, h => h.On!.Value);
        // One that is over, or whose account is closed, isn't in the forecast by itself, so what goes on elsewhere has to stay in the averages.
        foreach (var item in items.Where(i => i.Kind != RecurringKind.Transfer && i.MatchText.Length > 0 && i.Account.ClosedOn is null && i.Schedule.NextAfter(last) is not null))
        {
            var own = paid[item.Id].ToList();
            // One that its own account always paid costs no search.
            var dues = item.Schedule.Between(first.AddDays(match.DaysBefore), last).Where(d => !own.Any(p => IsFor(p, d))).ToList();
            if (dues.Count == 0) continue;
            var like = AboutAsMuch(item, rows.Where(r => r.AccountId != item.AccountId && !taken.Contains(r.Id)));
            var until = own.Count == 0 ? DateOnly.MinValue : own.Max();
            var twins = like.Where(r => r.Row.Date <= until).Select(r => r.Row.AccountId).ToHashSet();
            var may = Steady([.. like.Where(r => !twins.Contains(r.Row.AccountId))], dues, [], match.DaysAfter, IsOften(item));
            pairs.AddRange(dues.SelectMany(d => may.Where(r => IsFor(r.Row.Date, d)).Select(r => (item, d, r.Row, Math.Abs(r.Row.Date.DayNumber - d.DayNumber), r.Off))));
        }

        return OneEach(pairs);

        bool IsFor(DateOnly on, DateOnly due) => on >= due.AddDays(-match.DaysBefore) && on <= due.AddDays(match.DaysAfter);
    }

    /// <summary>Those with an item's words and no further from its amount than half, with how far in ten-thousandths. None for one that varies: any amount is its own.</summary>
    private static List<(Recurring.Candidate Row, long Off)> AboutAsMuch(RecurringItemEntity item, IEnumerable<Recurring.Candidate> rows) =>
        [.. rows.Where(r => r.MatchText.Contains(item.MatchText, StringComparison.Ordinal)).Select(r => (Row: r, Now: RecurringOccurrences.ToDue(item, r.Date)))
            .Where(r => !r.Now.Varies && Math.Sign(r.Row.AmountCents) == Math.Sign(r.Now.PlannedCents) && PaymentMatch.IsAbout(r.Row.AmountCents, r.Now.PlannedCents))
            .Select(r => (r.Row, (long)((Int128)Math.Abs(r.Row.AmountCents - r.Now.PlannedCents) * 10_000 / Math.Abs(r.Now.PlannedCents))))];

    /// <summary>
    /// All of them where each date has one at most. With several for one date, such as the week's groceries where a box is delivered too, only those of an amount that keeps coming, to the cent:
    /// on two dates at least, and on three of four between its first and its last.
    /// </summary>
    /// <param name="always">Whether only those will do even with one for each date.</param>
    /// <param name="paid">When the item was paid as planned: any besides are other things.</param>
    private static List<(Recurring.Candidate Row, long Off)> Steady(List<(Recurring.Candidate Row, long Off)> some, IReadOnlyList<DateOnly> dues, IReadOnlyCollection<int> paid, int reach, bool always)
    {
        if (some.Count == 0 || dues.Count == 0) return [];
        var near = some.Select(r => (It: r, Due: Nearest(r.Row.Date.DayNumber))).ToList();
        var times = near.Select(n => n.Due).Concat(paid.Where(p => Math.Abs(p - dues[Nearest(p)].DayNumber) <= reach).Select(Nearest));
        if (!always && times.GroupBy(t => t).All(g => g.Count() == 1)) return some;
        return [.. near.GroupBy(n => n.It.Row.AmountCents).Where(g => g.Select(n => n.Due).Distinct().Order().ToList() is { Count: > 1 } on && 4 * on.Count >= 3 * (on[^1] - on[0] + 1)).SelectMany(g => g.Select(n => n.It))];

        int Nearest(int day) => Enumerable.Range(0, dues.Count).MinBy(i => Math.Abs(dues[i].DayNumber - day));
    }

    /// <summary>A bill that comes more often than monthly. With one shop a week, a new box from there can't be told from the food by the dates.</summary>
    private static bool IsOften(RecurringItemEntity item) => item.Kind == RecurringKind.Bill && item.Schedule.PerYear > 12;

    /// <summary>One for each date and one date for each, those nearest to the amount first.</summary>
    private static List<StoodFor> OneEach(List<(RecurringItemEntity Item, DateOnly Due, Recurring.Candidate Row, int Days, long Off)> pairs)
    {
        var (found, dues, used) = (new List<StoodFor>(), new HashSet<(Guid, DateOnly)>(), new HashSet<Guid>());
        foreach (var (item, due, row, _, _) in pairs.OrderBy(p => p.Off).ThenBy(p => p.Days).ThenBy(p => p.Row.Date).ThenBy(p => p.Row.Id).ThenBy(p => p.Item.Id))
        {
            if (used.Contains(row.Id) || !dues.Add((item.Id, due))) continue;
            used.Add(row.Id);
            found.Add(new(item.Id, due, row.Date, row.Id, row.AmountCents));
        }

        return found;
    }

    /// <summary>The furthest from a due date that a payment at another amount can be and still be for it.</summary>
    private const int MostAway = 31;

    /// <summary>How early one can be for a date that is still to come, and how early when its amount came before.</summary>
    private const int MostEarly = 4, MostEarlyKnown = 7;

    /// <summary>The transfers from before a day that are like a recurring one's, by one side. They say nothing of how often another comes.</summary>
    private async Task<HashSet<Guid>> OlderAsync(IReadOnlyList<RecurringItemEntity> items, DateOnly before, CancellationToken ct)
    {
        var transfers = items.Where(i => i.Kind == RecurringKind.Transfer).ToLookup(i => i.AccountId);
        if (transfers.Count == 0) return [];
        var accounts = transfers.Select(t => t.Key).ToList();
        var rows = await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date < before && (t.TransferId != null || t.TransferAccountId != null))
            .Select(t => new Recurring.Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct);
        return [.. rows.Where(r => transfers[r.AccountId].Any(i => Like(i, r, occurrences.Match))).Select(r => r.Id)];
    }

    /// <summary>What was paid to one of these accounts, and is suggested as a transfer but not linked yet.</summary>
    /// <returns><c>IsOpen</c> is when nobody undid a link of either, or chose a category for one.</returns>
    private async Task<IReadOnlyList<(Transactions.Candidate Out, Transactions.Candidate In, bool IsOpen)>> UnlinkedAsync(HashSet<Guid> accounts, CancellationToken ct)
    {
        var apart = occurrences.Match.DaysApart;
        // Beside what was zeroed out as gone straight through, what came later counts as what it looks like until someone says: only one side of that would move here.
        var free = (await TransferCandidates.FreeAsync(db, apart, ct)).Where(c => !c.Passed).ToDictionary(c => c.Id);
        return [.. TransferMatcher.Suggest([.. free.Values], apart).Where(s => accounts.Contains(free[s.InId].AccountId) && !s.Undone)
            .Select(s => (free[s.OutId], free[s.InId], !free[s.OutId].Sorted && !free[s.InId].Sorted))];
    }

    /// <summary>What was paid or came in, from the first record on, that a recent payment could be like. Transfers aren't among them.</summary>
    private async Task<IReadOnlyList<Payment>> RecordsAsync(HashSet<Guid> matched, HashSet<Guid> paired, DateOnly start, CancellationToken ct)
    {
        var least = RecentPayments.LeastAlikeCents;
        var rows = await db.Transactions.AsNoTracking().Where(t => t.Date < start && t.TransferId == null && t.TransferAccountId == null && (t.AmountCents >= least || t.AmountCents <= -least))
            .Select(t => new Payment(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct);
        return [.. rows.Where(r => !matched.Contains(r.Id) && !paired.Contains(r.Id))];
    }

    /// <summary>One category's part of a payment in the recent weeks.</summary>
    private sealed record HistoryLine(Guid TransactionId, Guid AccountId, DateOnly Date, long AmountCents, Guid? CategoryId, Guid? ForBudgetId, CategoryKind? Kind, string? Category, string MatchText);

    /// <summary>The same id each time for the transfers between two accounts, and for no others.</summary>
    internal static Guid Between(Guid one, Guid two) =>
        new(System.Security.Cryptography.SHA256.HashData([.. one.ToByteArray(), .. two.ToByteArray()]).AsSpan(0, 16));
}
