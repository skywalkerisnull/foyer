using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Recurring;
using Prospera.Server.Transactions;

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
    private sealed record SpendingBudget(string Name, BudgetScheme Scheme, IReadOnlyList<Guid> Accounts, Guid? Main, bool HasEnvelopes, Weeks? History);

    /// <summary>Every budget that has an open account, whether or not anyone has set it up.</summary>
    private async Task<IReadOnlyList<SpendingBudget>> BudgetsAsync(Dictionary<Guid, AccountEntity> open, DateOnly start, CancellationToken ct)
    {
        var accounts = (await budgetLines.AccountsAsync(ct)).Where(a => open.ContainsKey(a.Key)).ToLookup(a => a.Value, a => a.Key);
        var stored = await db.Budgets.AsNoTracking().ToDictionaryAsync(b => b.Id, ct);
        var names = await db.People.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var since = start.AddDays(-7 * Weeks.Most);
        var used = await db.Transactions.Where(t => t.Date < start).GroupBy(t => t.AccountId)
            .Select(g => new { g.Key, Latest = g.Max(t => t.Date), Lately = g.Count(t => t.Date >= since) }).ToDictionaryAsync(g => g.Key, ct);
        var budgets = new List<SpendingBudget>();
        foreach (var own in accounts.OrderBy(a => a.Key))
        {
            var budget = stored.GetValueOrDefault(own.Key) ?? new() { Id = own.Key, StartWeek = BudgetCalendar.WeekStart(start) };
            var scheme = await budgetLines.SchemeAsync(budget, ct);
            var main = own.Where(id => open[id].Kind.HoldsCash()).OrderBy(id => open[id].Kind == AccountKind.Transaction ? 0 : 1)
                .ThenByDescending(id => used.GetValueOrDefault(id)?.Lately ?? 0).ThenBy(id => id).Select(id => (Guid?)id).FirstOrDefault();
            var active = own.Where(used.ContainsKey).ToList();
            var history = active.Count == 0 ? null : Weeks.Of(active.Min(id => open[id].OpeningDate), active.Max(id => used[id].Latest), start);
            budgets.Add(new(own.Key == BudgetEntity.JointId ? "Joint" : names[own.Key], scheme, [.. own], main, scheme.Envelopes.Any(e => !(e.ArchivedFrom <= start)), history));
        }

        return budgets;
    }

    /// <summary>
    /// A flow with nothing going on or coming off a loan or card that stays as it is. What a loan is paid still leaves the cash
    /// account, and what a card buys is taken from the budget's main account. Null when nothing is left of it.
    /// </summary>
    private static Flow? Standing(Flow flow, HashSet<Guid> still, IReadOnlyList<SpendingBudget> budgets)
    {
        if (flow.Kind != FlowKind.Transfer)
            return still.Contains(flow.Account) ? (MainOf(flow.Account, budgets) is { } main ? flow with { Account = main } : null) : flow;
        var (from, to) = (still.Contains(flow.Account), still.Contains(flow.ToAccount!.Value));
        if (!from && !to) return flow;
        // The card's purchases have left the main account already, so paying it off would count them again.
        if ((from && to) || budgets.Any(b => b.Accounts.Contains(from ? flow.Account : flow.ToAccount.Value))) return null;
        return to ? flow with { Kind = FlowKind.Bill, ToAccount = null, Index = Indexation.None } : flow with { Kind = FlowKind.Income, Account = flow.ToAccount.Value, ToAccount = null };
    }

    private static Guid? MainOf(Guid account, IReadOnlyList<SpendingBudget> budgets) => budgets.FirstOrDefault(b => b.Accounts.Contains(account))?.Main;

    /// <summary>A line for each envelope, at its weekly amounts, less the bills that are in the forecast by themselves.</summary>
    private static IEnumerable<SpendingLine> EnvelopeLines(IReadOnlyList<SpendingBudget> budgets, IReadOnlyList<RecurringItemEntity> items, DateOnly start)
    {
        foreach (var budget in budgets)
        {
            if (budget is not { HasEnvelopes: true, Main: { } main }) continue;
            foreach (var envelope in budget.Scheme.Envelopes.Where(e => !(e.ArchivedFrom <= start)))
            {
                var bills = envelope.Kind == EnvelopeKind.SetAside ? budget.Scheme.BillsWeekly(envelope, items, start) : 0;
                var amounts = envelope.Amounts.OrderBy(a => a.FromWeek).ToList();
                var begins = budget.Scheme.StartOf(envelope);
                for (var i = 0; i < amounts.Count; i++)
                {
                    var from = amounts[i].FromWeek > begins ? amounts[i].FromWeek : begins;
                    DateOnly? to = i + 1 < amounts.Count ? amounts[i + 1].FromWeek.AddDays(-1) : null;
                    if (envelope.ArchivedFrom is { } archived && !(to < archived)) to = archived.AddDays(-1);
                    if (to < start || to < from || amounts[i].WeeklyCents <= bills) continue;
                    // An amount that is still to come was decided as at its own week.
                    DateOnly? later = from > start ? from : null;
                    yield return new(envelope.Id, envelope.Name, main, amounts[i].WeeklyCents - bills, From: later, To: to, AmountAsAt: later);
                }
            }
        }
    }

    /// <summary>
    /// Stands recent weeks in for what nobody has entered: spending where a budget has no envelopes, income where it has no
    /// recurring income, and transfers where nothing recurring makes them. What paid a recurring item is left out of all three.
    /// </summary>
    private async Task<(List<Flow> Flows, List<SpendingLine> Spending)> HistoryAsync(IReadOnlyList<SpendingBudget> budgets, Dictionary<Guid, AccountEntity> open,
        List<RecurringItemEntity> items, HashSet<Guid> repaid, HashSet<Guid> still, DateOnly start, List<Gap> gaps, CancellationToken ct)
    {
        var (flows, spending) = (new List<Flow>(), new List<SpendingLine>());
        var known = budgets.Where(b => b is { History: not null, Main: not null }).ToList();
        foreach (var budget in budgets.Where(b => b is { HasEnvelopes: false, History: null, Main: not null }))
        {
            gaps.Add(new(ForecastGapKind.NoHistory, budget.Name,
                "There are no envelopes and no full week of transactions, so its spending isn't in the forecast. Import transactions or set up envelopes.", budget.Main));
        }

        if (known.Count == 0) return (flows, spending);
        var (first, last) = (known.Min(b => b.History!.From), known.Max(b => b.History!.To));
        var matched = items.Count == 0 ? [] : (await occurrences.BetweenAsync(first.AddDays(-OccurrenceMatcher.Margin), last.AddDays(OccurrenceMatcher.Margin), ct))
            .Select(o => o.Occurrence.TransactionId).OfType<Guid>().ToHashSet();
        var recent = db.Transactions.AsNoTracking().Where(t => t.Date >= first && t.Date <= last);
        var lines = await (from l in CategoryLines.Query(db, recent.Where(t => t.TransferId == null && t.TransferAccountId == null))
                           join c in db.Categories on l.CategoryId equals c.Id into sorted
                           from c in sorted.DefaultIfEmpty()
                           select new { l.TransactionId, l.AccountId, l.Date, l.AmountCents, Kind = (CategoryKind?)c!.Kind }).ToListAsync(ct);
        lines.RemoveAll(l => matched.Contains(l.TransactionId));
        var next = BudgetCalendar.WeekStart(start).AddDays(7);
        var weekly = new Schedule(Forecasting.Frequency.Weekly, next);

        foreach (var budget in known)
        {
            var (weeks, main) = (budget.History!, budget.Main!.Value);
            var own = lines.Where(l => budget.Accounts.Contains(l.AccountId) && l.Date >= weeks.From && l.Date <= weeks.To).ToList();
            // What hasn't been sorted goes by its direction. A refund in a spending category is less spent.
            var income = own.Where(l => l.Kind == CategoryKind.Income || (l.Kind is null && l.AmountCents > 0)).Sum(l => l.AmountCents);
            var spent = income - own.Sum(l => l.AmountCents);
            if (!budget.HasEnvelopes)
            {
                var average = weeks.Average(spent, moneyOut: true);
                if (average > 0) spending.Add(new(budget.Scheme.Budget.Id, "Everyday spending", main, average));
                gaps.Add(new(ForecastGapKind.SpendingFromHistory, budget.Name,
                    "Spending is the average of these weeks, rising with inflation. Transfers and recurring items are left out, so add regular bills and mark loan repayments as transfers, or they are counted twice. Set up envelopes to use your own plan instead.",
                    main, WeeklyCents: average, Over: weeks));
            }

            var hasIncome = items.Any(i => i.Kind == RecurringKind.Income && budget.Accounts.Contains(i.AccountId) && i.Schedule.NextAfter(start.AddDays(-1)) is not null);
            if (hasIncome || weeks.Average(income, moneyOut: false) is not (> 0 and var earned)) continue;
            flows.Add(new(budget.Scheme.Budget.Id, "Recent income", FlowKind.Income, main, null, earned, weekly, Indexation.Wages));
            gaps.Add(new(ForecastGapKind.IncomeFromHistory, budget.Name,
                "Income is the average of these weeks, taken to be after tax and to rise with wages. Add each regular pay, with its amount before tax, so that tax and super can be worked out.",
                main, WeeklyCents: earned, Over: weeks));
        }

        await AddTransfersAsync();
        return (flows, spending);

        async Task AddTransfersAsync()
        {
            var linked = from t in recent.Where(t => t.TransferId != null && t.AmountCents < 0)
                         join o in db.Transactions on t.TransferId equals o.TransferId
                         where o.Id != t.Id
                         select new { t.Id, OtherId = (Guid?)o.Id, t.Date, From = t.AccountId, To = o.AccountId, Cents = -t.AmountCents };
            var marked = from t in recent.Where(t => t.TransferAccountId != null)
                         select new
                         {
                             t.Id, OtherId = (Guid?)null, t.Date, From = t.AmountCents < 0 ? t.AccountId : t.TransferAccountId!.Value,
                             To = t.AmountCents < 0 ? t.TransferAccountId!.Value : t.AccountId, Cents = Math.Abs(t.AmountCents),
                         };
            var moves = (await linked.ToListAsync(ct)).Concat(await marked.ToListAsync(ct))
                .Where(m => !matched.Contains(m.Id) && !(m.OtherId is { } id && matched.Contains(id)) && open.ContainsKey(m.From) && open.ContainsKey(m.To));
            // Everything a budget earns and spends is on its main account, so its transfers are too.
            Guid At(Guid account) => MainOf(account, budgets) ?? account;
            static (Guid, Guid) Pair(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
            var planned = items.Where(i => i.OtherAccountId is not null && i.Schedule.NextAfter(start.AddDays(-1)) is not null)
                .Select(i => Pair(At(i.AccountId), At(i.OtherAccountId!.Value))).ToHashSet();

            foreach (var pair in moves.Select(m => (m.Date, m.Cents, From: At(m.From), To: At(m.To))).Where(m => m.From != m.To).GroupBy(m => Pair(m.From, m.To)).OrderBy(p => p.Key))
            {
                var (one, two) = pair.Key;
                if (planned.Contains(pair.Key) || repaid.Contains(one) || repaid.Contains(two)) continue;
                var budget = known.FirstOrDefault(b => b.Main == one || b.Main == two);
                if (budget is null) continue;
                var weeks = budget.History!;
                var net = pair.Where(m => m.Date >= weeks.From && m.Date <= weeks.To).Sum(m => m.From == one ? m.Cents : -m.Cents);
                var (from, to) = net >= 0 ? (one, two) : (two, one);
                // An envelope that covers it has it in its own amount.
                if (budgets.Any(b => b.HasEnvelopes && b.Main == from && b.Scheme.OfTransfer(to, false, start) is { Kind: LineKind.Envelope })) continue;
                var average = weeks.Average(Math.Abs(net), moneyOut: true);
                var flow = new Flow(Between(one, two), $"Transfers to {open[to].Name}", FlowKind.Transfer, from, to, average, weekly);
                if (average == 0 || Standing(flow, still, budgets) is not { } kept) continue;
                flows.Add(kept);
                gaps.Add(new(ForecastGapKind.TransfersFromHistory, open[to].Name,
                    $"Transfers from {open[from].Name} are the average of these weeks. Add a recurring transfer to use your own plan instead.", to, WeeklyCents: average, Over: weeks));
            }
        }
    }

    /// <summary>The same id each time for the transfers between two accounts, and for no others.</summary>
    private static Guid Between(Guid one, Guid two) =>
        new(System.Security.Cryptography.SHA256.HashData([.. one.ToByteArray(), .. two.ToByteArray()]).AsSpan(0, 16));
}
