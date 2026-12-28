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

/// <summary>Whole weeks, from a Monday to a Sunday.</summary>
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
        var end = BudgetCalendar.WeekStart(latest < start ? latest.AddDays(1) : start);
        var (first, began) = (end.AddDays(-7 * Most), BudgetCalendar.WeekStart(recordsBegin.AddDays(6)));
        if (began > first) first = began;
        return first < end ? new(first, end.AddDays(-1)) : null;
    }

    /// <summary>A total as an amount a week: rounded up for money out and down for money in, so a plan errs towards caution.</summary>
    public long Average(long cents, bool moneyOut) => cents <= 0 ? 0 : (cents + (moneyOut ? Count - 1 : 0)) / Count;
}

/// <summary>What the forecast takes week-to-week spending from: envelopes, or recent transactions where there are none.</summary>
public sealed partial class PlanBuilder
{
    /// <param name="Main">The everyday account it spends from: the one with the most transactions lately. Null when it has no cash account.</param>
    /// <param name="HasEnvelopes">Whether any envelope is running or still to start.</param>
    /// <param name="History">The weeks its averages are of; null when there isn't a full one.</param>
    /// <param name="Since">Its first transaction, before which nobody can say what was there.</param>
    private sealed record SpendingBudget(string Name, BudgetScheme Scheme, IReadOnlyList<Guid> Accounts, Guid? Main, bool HasEnvelopes, Weeks? History, DateOnly? Since);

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
            var budget = stored.GetValueOrDefault(own.Key) ?? new() { Id = own.Key, StartWeek = BudgetCalendar.WeekStart(start) };
            var scheme = await budgetLines.SchemeAsync(budget, ct);
            var main = own.Where(id => open[id].Kind.HoldsCash()).OrderBy(id => open[id].Kind == AccountKind.Transaction ? 0 : 1)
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
    private static DateOnly OnMonday(DateOnly day) => BudgetCalendar.WeekStart(day.AddDays(6));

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

    /// <summary>
    /// Stands recent weeks in for what nobody has entered: spending where a budget has no envelopes, all money in besides its
    /// recurring income, and transfers where nothing recurring makes them. What is like a recurring item's payments is left out of
    /// all three, even from before the item's first date, because the item is in the forecast by itself. Two payments that look
    /// like one transfer, and can be no other, are one here before anyone links them: neither is spending or income. A one-off
    /// (<see cref="OneOffs"/>) isn't repeated.
    /// </summary>
    /// <param name="taxed">Whether the run works tax out, and so pays its refunds itself.</param>
    private async Task<(List<Flow> Flows, List<SpendingLine> Spending, Dictionary<(Guid Budget, Guid Account), long> Covered, HashSet<Guid> Spends)> HistoryAsync(IReadOnlyList<SpendingBudget> budgets, Dictionary<Guid, AccountEntity> open,
        IReadOnlyList<PlanAccount> accounts, List<RecurringItemEntity> items, IReadOnlyList<RecurringItemEntity> every, HashSet<Guid> repaid, HashSet<Guid> still, Dictionary<Guid, PaidDown> paidDown, bool taxed, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var (flows, spending) = (new List<Flow>(), new List<SpendingLine>());
        var known = budgets.Where(b => b is { History: not null, Main: not null }).ToList();
        foreach (var budget in budgets.Where(b => b is { HasEnvelopes: false, History: null, Main: not null }))
        {
            gaps.Add(new(ForecastGapKind.NoHistory, budget.Name,
                "There are no envelopes and no full week of transactions, so its spending isn't in the forecast. Import transactions or set up envelopes.", budget.Main));
        }

        var covered = new Dictionary<(Guid, Guid), long>();
        // Without records nothing says that an envelope's categories have no spending.
        var spends = budgets.Where(b => b is { HasEnvelopes: true, History: null }).SelectMany(b => b.Scheme.Envelopes).Where(e => e.Categories.Count > 0).Select(e => e.Id).ToHashSet();
        if (known.Count == 0) return (flows, spending, covered, spends);
        var (first, last) = (known.Min(b => b.History!.From), known.Max(b => b.History!.To));
        var (matched, times) = await RecurringAsync(every, first, last, ct);
        var recent = db.Transactions.AsNoTracking().Where(t => t.Date >= first && t.Date <= last);
        var lines = await (from l in CategoryLines.Query(db, recent.Where(t => t.TransferId == null && t.TransferAccountId == null))
                           join t in db.Transactions on l.TransactionId equals t.Id
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           select new { l.TransactionId, l.AccountId, l.Date, l.AmountCents, l.CategoryId, l.ForBudgetId, Kind = (CategoryKind?)c!.Kind, Category = c!.Name, t.MatchText }).ToListAsync(ct);
        lines.RemoveAll(l => matched.Contains(l.TransactionId));
        var weekly = new Schedule(Forecasting.Frequency.Weekly, OnMonday(start));
        var suggested = await UnlinkedAsync([.. open.Keys], ct);
        // Someone who said whom a payment was for, or gave it a category, has said that it was spent or earned.
        var said = lines.Where(l => l.ForBudgetId is not null).Select(l => l.TransactionId).ToHashSet();
        var pairs = suggested.Where(s => s.Sure && !matched.Contains(s.Out.Id) && !matched.Contains(s.In.Id) && !said.Contains(s.Out.Id) && !said.Contains(s.In.Id)).ToList();
        var paired = pairs.SelectMany(s => new[] { s.Out.Id, s.In.Id }).ToHashSet();
        lines.RemoveAll(l => paired.Contains(l.TransactionId));
        // Interest, dividends and tax refunds that the run pays by itself.
        var earning = accounts.Where(a => a.Terms is SavingsTerms terms && (terms.BonusBp > 0 || terms.BaseRates.Any(r => r.RateBp > 0))).Select(a => a.Id).ToHashSet();
        var dividends = accounts.Select(a => a.Terms is GrowthTerms { IncomeYieldBp: > 0, IncomePaidTo: { } into } ? into : (Guid?)null).OfType<Guid>().ToHashSet();
        lines.RemoveAll(l => l.AmountCents > 0 && (l.Kind is null or CategoryKind.Income) && ((earning.Contains(l.AccountId) && Says(l.Category, l.MatchText, "Interest"))
            || (dividends.Contains(l.AccountId) && Says(l.Category, l.MatchText, "Dividend", "Distribution")) || (taxed && IsTaxRefund(l.Category, l.MatchText))));
        var loose = suggested.Where(s => !paired.Contains(s.Out.Id)).DistinctBy(s => s.Out.Id).ToList();
        var unlinked = loose.Where(s => repaid.Contains(s.In.AccountId) && !matched.Contains(s.Out.Id)).Select(s => s.Out).ToList();
        var alike = loose.Select(s => s.Out.Id).ToHashSet();

        // A purchase is the spending of the budget it was for, so a payment that only pays that back is left out of the transfers.
        var sharing = known[0].Scheme.Sharing;
        var owing = await budgetLines.OwingAsync(known[0].Scheme, last, ct);

        var its = known.Select(budget =>
        {
            var weeks = budget.History!;
            var own = lines.Where(l => l.Date >= weeks.From && l.Date <= weeks.To && (l.Kind != CategoryKind.Income && sharing.BudgetByAccount.ContainsKey(l.AccountId)
                ? sharing.Resolve(l.AccountId, l.CategoryId, l.ForBudgetId, l.Date).Budget == budget.Scheme.Budget.Id : budget.Accounts.Contains(l.AccountId))).ToList();
            // What hasn't been sorted goes by its direction. A refund in a spending category is less spent.
            var came = own.Where(l => l.Kind == CategoryKind.Income || (l.Kind is null && l.AmountCents > 0)).ToList();
            var went = own.Where(l => l.Kind != CategoryKind.Income && !(l.Kind is null && l.AmountCents > 0)).ToList();
            // Each is told by the rest of the average it would be in.
            var averaged = !budget.HasEnvelopes ? went : [.. went.Where(l => l.CategoryId is { } id && budget.Scheme.CanCoverCategory(id, start))];
            var big = budget.Since is { } since && since <= weeks.From.AddDays(-OneOffs.DaysBefore)
                ? new[] { (Lines: came, Sign: 1), (Lines: averaged, Sign: -1) }.SelectMany(way => OneOffs.Big([.. way.Lines.GroupBy(l => l.TransactionId)
                    .Select(g => (g.Key, Cents: way.Sign * g.Sum(l => l.AmountCents))).Where(p => p.Cents > 0)], weeks.Count).Select(p => (p.Id, Cents: way.Sign * p.Cents, Text: way.Lines.First(l => l.TransactionId == p.Id).MatchText))).ToList()
                : [];
            return (Budget: budget, Came: came, Went: went, Averaged: averaged, Big: big);
        }).ToList();
        var once = await OnceAsync([.. its.SelectMany(b => b.Big)], start, ct);

        foreach (var (budget, came, went, averaged, big) in its)
        {
            var (weeks, main) = (budget.History!, budget.Main!.Value);
            var income = came.Where(l => !once.Contains(l.TransactionId)).Sum(l => l.AmountCents);
            var spent = -averaged.Where(l => !once.Contains(l.TransactionId)).Sum(l => l.AmountCents);
            var left = big.Where(b => once.Contains(b.Id)).ToLookup(b => b.Cents > 0, b => Math.Abs(b.Cents));
            LeaveOut(left[true].ToList(), ForecastGapKind.OneOffIncomeLeftOut, "income");
            LeaveOut(left[false].ToList(), ForecastGapKind.OneOffSpendingLeftOut, "a bill");

            void LeaveOut(List<long> cents, ForecastGapKind kind, string recurring)
            {
                if (cents.Count == 0) return;
                var (all, one) = (Web.MoneyText.Format(cents.Sum()), cents.Count == 1);
                gaps.Add(new(kind, budget.Name, (one ? $"One payment of {all} is" : $"{cents.Count} payments, {all} in all, are")
                    + $" far bigger than the rest since {Date(weeks.From)}, and nothing like {(one ? "it" : "them")} is in your records, so {(one ? "it isn't" : "they aren't")} repeated in the forecast. "
                    + $"If {(one ? "it" : "one")} will come again, add it as {recurring}.", main));
            }

            if (!budget.HasEnvelopes)
            {
                var average = weeks.Average(spent, moneyOut: true);
                if (average > 0) spending.Add(new(budget.Scheme.Budget.Id, "Everyday spending", main, average));
                var twice = unlinked.Count(t => budget.Accounts.Contains(t.AccountId) && t.Date >= weeks.From && t.Date <= weeks.To);
                var taken = pairs.Count(p => budget.Accounts.Contains(p.Out.AccountId) && p.Out.Date >= weeks.From && p.Out.Date <= weeks.To);
                gaps.Add(new(ForecastGapKind.SpendingFromHistory, budget.Name,
                    "Spending is the average of these weeks, rising with inflation, without transfers and recurring items. " + twice switch
                    {
                        0 => "",
                        1 => "One loan or card repayment in it isn't linked as a transfer, so it is counted twice. Link it under Transfers. ",
                        _ => $"{twice} loan or card repayments in it aren't linked as transfers, so they are counted twice. Link them under Transfers. ",
                    } + taken switch
                    {
                        0 => "",
                        1 => "One payment that looks like a transfer to your own account is taken as one, so it isn't in this. Check it under Transfers. ",
                        _ => $"{taken} payments that look like transfers to your own accounts are taken as that, so they aren't in this. Check them under Transfers. ",
                    } + "Set up envelopes to use your own plan instead.",
                    main, WeeklyCents: average, Over: weeks, TransferSuggestions: twice + taken));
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
                    spending.Add(new(budget.Scheme.Budget.Id, "Spending outside the envelopes", main, average));
                    gaps.Add(new(ForecastGapKind.SpendingOutsideEnvelopes, budget.Name,
                        "This is spent in categories that no envelope covers, besides what the envelopes have. It is the average of these weeks, rising with inflation. Give the categories an envelope to use your own plan instead.",
                        main, WeeklyCents: average, Over: weeks));
                }

                if (unsorted > 0)
                {
                    var likely = unknown.Count(l => alike.Contains(l.TransactionId));
                    gaps.Add(new(ForecastGapKind.UnsortedSpending, budget.Name,
                        "This has no category yet, so it isn't in the forecast: an envelope may cover it already. If it is other spending, there will be less money than this shows. " + likely switch
                        {
                            0 => "Sort it to be sure.",
                            1 => "One of the payments may be a transfer to your own account: confirm it under Transfers, and sort the rest.",
                            _ => $"{likely} of the payments may be transfers to your own accounts: confirm them under Transfers, and sort the rest.",
                        }, main, WeeklyCents: unsorted, Over: weeks, TransferSuggestions: likely));
                }
            }

            var recurring = items.Where(i => i.Kind == RecurringKind.Income && budget.Accounts.Contains(i.AccountId) && i.Schedule.NextAfter(start.AddDays(-1)) is not null).ToList();
            if (recurring.Count > 0)
            {
                // The items pay theirs. One that was hardly recognised in these weeks may be in here under other words, so what it should have paid comes off.
                var missing = recurring.Sum(i => MissingFrom(i, weeks));
                if (weeks.Average(income - missing, moneyOut: false) is not (> 0 and var other)) continue;
                flows.Add(new(budget.Scheme.Budget.Id, "Other money in", FlowKind.Income, main, null, other, weekly, Indexation.Inflation));
                gaps.Add(new(ForecastGapKind.OtherIncomeFromHistory, budget.Name,
                    "This comes in besides the recurring income, such as what someone pays in from an account that isn't here. It is the average of these weeks, rising with inflation. "
                    + (missing > 0 ? "It leaves out what recurring income should have paid, as few of its payments were recognised. " : "") + "Add what comes regularly as recurring income to use your own plan instead.",
                    main, WeeklyCents: other, Over: weeks));
                continue;
            }

            if (weeks.Average(income, moneyOut: false) is not (> 0 and var earned)) continue;
            flows.Add(new(budget.Scheme.Budget.Id, "Recent income", FlowKind.Income, main, null, earned, weekly, Indexation.Wages));
            gaps.Add(new(ForecastGapKind.IncomeFromHistory, budget.Name,
                "Income is the average of these weeks, taken to be after tax and to rise with wages. Add each regular pay, with its amount before tax, so that tax and super can be worked out.",
                main, WeeklyCents: earned, Over: weeks));
        }

        await AddTransfersAsync();
        return (flows, spending, covered, spends);

        static bool Says(string? category, string text, params string[] words) => words.Any(w => (category ?? text).Contains(w, StringComparison.OrdinalIgnoreCase));

        static bool IsTaxRefund(string? category, string text) => Says(category, text, "Tax refund", "Taxation office") || (category is null && text.Split(' ')[0] == "ATO");

        // Its dates in the weeks that nothing was recognised for, when that is most of them. It may have been entered since, so its dates go back past the first.
        long MissingFrom(RecurringItemEntity item, Weeks weeks)
        {
            var from = open[item.AccountId].OpeningDate is var opened && opened > weeks.From ? opened : weeks.From;
            var expected = item.Schedule.BackTo(from).Count(d => d <= weeks.To) + item.Schedule.CountBetween(from, weeks.To);
            var paid = times.Count(t => t.Item == item.Id && t.On >= from && t.On <= weeks.To);
            return 2 * paid >= expected ? 0 : (expected - paid) * Math.Abs(item.AmountNext(start).AmountCents);
        }

        async Task AddTransfersAsync()
        {
            var linked = from t in recent.Where(t => t.TransferId != null && t.AmountCents < 0)
                         join o in db.Transactions on t.TransferId equals o.TransferId
                         where o.Id != t.Id
                         select new { t.Id, OtherId = o.Id, t.Date, From = t.AccountId, To = o.AccountId, Cents = -t.AmountCents };
            // What was marked on both accounts moved once. The two are put together before the weeks are cut, or a side at the edge would count alone.
            var marked = (await BudgetLines.MarkedMovesAsync(db.Transactions, ct)).Where(m => m.On >= first && m.On <= last && !matched.Overlaps(IdsOf(m))).ToList();
            var chosen = await db.Transactions.Where(t => t.Date >= first && (t.TransferId != null || t.TransferAccountId != null) && (t.ForBudgetId != null || t.SettledFor != null))
                .Select(t => new { t.Id, For = t.ForChosenBy == ForSource.Person ? t.ForBudgetId : t.SettledFor ?? t.ForBudgetId }).ToDictionaryAsync(t => t.Id, t => t.For, ct);
            var moves = (await linked.ToListAsync(ct)).Where(m => !matched.Contains(m.Id) && !matched.Contains(m.OtherId)).Select(m => (m.Date, Cents: m.Cents - owing.PaidBack(m.Id), Ends: Whose(m.From, m.To, m.Date, [m.Id, m.OtherId])))
                .Concat(marked.Select(m => (Date: m.On, m.Cents, Ends: Whose(m.From, m.To, m.On, IdsOf(m)))))
                .Concat(pairs.Where(p => p.Out.Date >= first && p.Out.Date <= last).Select(p => (p.Out.Date, Cents: -p.Out.AmountCents, Ends: Whose(p.Out.AccountId, p.In.AccountId, p.Out.Date, [])))).Select(m => (m.Date, m.Cents, m.Ends.From, m.Ends.To)).Where(m => open.ContainsKey(m.From) && open.ContainsKey(m.To)).ToList();
            // What those paid back is taken off apart, since one can have reached accounts of several budgets.
            var back = owing.Crossings.Where(c => c.PaidBack > 0).SelectMany(c => marked.Where(m => IdsOf(m).Contains(c.Crossing.Id) && sharing.BudgetByAccount.GetValueOrDefault(m.To) == c.Crossing.To).Take(1)
                .Select(m => (Date: m.On, Cents: -c.PaidBack, From: At(m.From), To: At(m.To)))).ToList();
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

            static IEnumerable<Guid> IdsOf(MarkedMove m) => m.Arrived.Select(a => a.Side.Id).Concat(m.Left is null ? [] : [m.Left.Id]);
            // Everything a budget earns and spends is on its main account, so its transfers are too.
            Guid At(Guid account) => MainOf(account, budgets) ?? account;
            static (Guid, Guid) Pair(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
            var planned = items.Where(i => i.OtherAccountId is not null && i.Schedule.NextAfter(start.AddDays(-1)) is not null)
                .Select(i => Pair(At(i.AccountId), At(i.OtherAccountId!.Value))).ToHashSet();

            foreach (var pair in moves.Select(m => (m.Date, m.Cents, From: At(m.From), To: At(m.To))).Concat(back).Where(m => m.From != m.To).GroupBy(m => Pair(m.From, m.To)).OrderBy(p => p.Key))
            {
                var (one, two) = pair.Key;
                if (planned.Contains(pair.Key) || repaid.Contains(one) || repaid.Contains(two)) continue;
                var budget = known.FirstOrDefault(b => b.Main == one || b.Main == two);
                if (budget is null) continue;
                var weeks = budget.History!;
                var net = pair.Where(m => m.Date >= weeks.From && m.Date <= weeks.To).Sum(m => m.From == one ? m.Cents : -m.Cents);
                var (from, to) = net >= 0 ? (one, two) : (two, one);
                var average = weeks.Average(Math.Abs(net), moneyOut: true);
                // An envelope that covers it has it in its own amount.
                if (budgets.FirstOrDefault(b => b.HasEnvelopes && b.Main == from && b.Scheme.OfTransfer(to, false, start) is { Kind: LineKind.Envelope }) is { } covering)
                {
                    covered[(covering.Scheme.Budget.Id, to)] = average;
                    continue;
                }

                var flow = new Flow(Between(one, two), $"Transfers to {open[to].Name}", FlowKind.Transfer, from, to, average, weekly);
                if (average == 0 || Standing(flow, still, paidDown, budgets) is not { } kept) continue;
                flows.Add(kept);
                gaps.Add(new(ForecastGapKind.TransfersFromHistory, open[to].Name,
                    $"Transfers from {open[from].Name} are the average of these weeks. Add a recurring transfer to use your own plan instead.", to, WeeklyCents: average, Over: weeks));
            }
        }
    }

    /// <summary>
    /// The transactions that recurring items stand for: those that paid one, and those like the ones that pay it, whatever their
    /// dates. An item is paid once a day at most, so of two alike on one day it stands for one. The other half of a transfer is
    /// left out with it, linked or not. Also the days that each item was paid.
    /// </summary>
    private async Task<(HashSet<Guid> Taken, IReadOnlyCollection<(Guid Item, DateOnly? On)> Times)> RecurringAsync(IReadOnlyList<RecurringItemEntity> items, DateOnly first, DateOnly last, CancellationToken ct)
    {
        if (items.Count == 0) return ([], []);
        var found = (await occurrences.BetweenAsync(first.AddDays(-OccurrenceMatcher.Margin), last.AddDays(OccurrenceMatcher.Margin), ct))
            .Where(o => o.Occurrence.TransactionId is not null).Select(o => (Item: o.Item.Id, On: o.Occurrence.PaidOn, Id: o.Occurrence.TransactionId!.Value)).ToList();
        var taken = found.Select(f => f.Id).ToHashSet();
        var had = found.Select(f => (f.Item, f.On)).ToHashSet();
        var (from, to) = (first.AddDays(-TransferMatcher.MaxDaysApart), last.AddDays(TransferMatcher.MaxDaysApart));
        var accounts = items.SelectMany(i => new[] { i.AccountId, i.OtherAccountId ?? i.AccountId }).Distinct().ToList();
        var rows = (await db.Transactions.AsNoTracking().Where(t => accounts.Contains(t.AccountId) && t.Date >= from && t.Date <= to)
            .Select(t => new Recurring.Candidate(t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText)).ToListAsync(ct))
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToLookup(t => t.AccountId);
        foreach (var item in items.OrderBy(i => i.Id))
        {
            foreach (var row in rows[item.AccountId])
            {
                if (Like(item, row) && !taken.Contains(row.Id) && had.Add((item.Id, row.Date))) taken.Add(row.Id);
            }

            if (item.OtherAccountId is not { } other) continue;
            foreach (var row in rows[item.AccountId].Where(r => taken.Contains(r.Id) && Like(item, r)))
            {
                var half = rows[other].Where(r => r.AmountCents == -row.AmountCents && !taken.Contains(r.Id) && Math.Abs(r.Date.DayNumber - row.Date.DayNumber) <= TransferMatcher.MaxDaysApart)
                    .MinBy(r => Math.Abs(r.Date.DayNumber - row.Date.DayNumber));
                if (half is not null) taken.Add(half.Id);
            }
        }

        return (taken, had);

        // By the amount in force when it was paid, or on a date it could have been early or late for.
        static bool Like(RecurringItemEntity item, Recurring.Candidate row) =>
            new[] { -OccurrenceMatcher.DaysAfter, 0, OccurrenceMatcher.DaysBefore }.Any(days => OccurrenceMatcher.Recognises(RecurringOccurrences.ToDue(item, row.Date.AddDays(days)), row));
    }

    /// <summary>What was paid to one of these accounts, and is suggested as a transfer but not linked yet.</summary>
    /// <returns><c>Sure</c> is when neither side can be part of another transfer, and nobody chose a category for either.</returns>
    private async Task<IReadOnlyList<(Transactions.Candidate Out, Transactions.Candidate In, bool Sure)>> UnlinkedAsync(HashSet<Guid> accounts, CancellationToken ct)
    {
        var free = (await TransferCandidates.FreeAsync(db, ct)).ToDictionary(c => c.Id);
        return [.. TransferMatcher.Suggest([.. free.Values]).Where(s => !s.Undone && accounts.Contains(free[s.InId].AccountId))
            .Select(s => (free[s.OutId], free[s.InId], s.Unambiguous && !free[s.OutId].Sorted && !free[s.InId].Sorted))];
    }

    /// <summary>Those of these payments that nothing else the household has is like, whatever its date or account.</summary>
    private async Task<HashSet<Guid>> OnceAsync(IReadOnlyList<(Guid Id, long Cents, string Text)> big, DateOnly start, CancellationToken ct)
    {
        if (big.Count == 0) return [];
        var least = big.Min(b => Math.Abs(b.Cents)) / 2;
        var rows = await db.Transactions.AsNoTracking().Where(t => t.Date < start && (t.AmountCents >= least || t.AmountCents <= -least)).Select(t => new { t.Id, t.AmountCents, t.MatchText }).ToListAsync(ct);
        return [.. big.Where(b => !rows.Any(r => r.Id != b.Id && OneOffs.IsLike(b.Cents, b.Text, r.AmountCents, r.MatchText))).Select(b => b.Id)];
    }

    /// <summary>The same id each time for the transfers between two accounts, and for no others.</summary>
    private static Guid Between(Guid one, Guid two) =>
        new(System.Security.Cryptography.SHA256.HashData([.. one.ToByteArray(), .. two.ToByteArray()]).AsSpan(0, 16));
}
