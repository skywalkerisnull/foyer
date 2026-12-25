namespace Prospera.Forecasting;

/// <summary>Where everything stands at the close of a day, and what happened since the point before.</summary>
/// <remarks>
/// For every point: the change in cash = money in − money out + one-off + the rise in what is owed on cards, where cash is the
/// balances of the everyday, offset and savings accounts.
/// </remarks>
/// <param name="AssetsCents">The balances above zero.</param>
/// <param name="DebtsCents">The balances below zero, as a positive amount.</param>
/// <param name="MoneyInCents">
/// Cash that came into the everyday, offset and savings accounts from outside them: pays, other income, savings interest,
/// dividends paid out, tax refunds, and regular transfers from other accounts.
/// </param>
/// <param name="MoneyOutCents">
/// Cash that left them for outside: bills, spending, tax bills, loan repayments, and regular transfers to other accounts. What a card
/// pays for, and the interest on it, counts when it is charged; paying the card doesn't count again, and money back on it takes away.
/// </param>
/// <param name="OneOffCents">Transfers made once between them and the household's other accounts, such as a deposit on a home: in, less out.</param>
/// <param name="InterestChargedCents">On loans and cards. A loan's is paid through its repayments, so it isn't in money out by itself; a card's is.</param>
/// <param name="InterestEarnedCents">On savings; also in money in.</param>
/// <param name="NetWorthByPerson">Each owner's part. The parts add up to the household's.</param>
public sealed record MonthPoint(DateOnly Date, IReadOnlyDictionary<Guid, long> Balances, long AssetsCents, long DebtsCents, long NetWorthCents,
    long MoneyInCents, long MoneyOutCents, long InterestChargedCents, long InterestEarnedCents, IReadOnlyDictionary<Guid, long> NetWorthByPerson,
    long OneOffCents);

public static class MonthSeries
{
    /// <summary>
    /// The start, as it opened; each month end; and the end. A run that starts on a month's last day has two points for that day,
    /// as it opened and as it closed.
    /// </summary>
    public static IReadOnlyList<MonthPoint> From(ForecastResult result)
    {
        var plan = result.Plan;
        var balances = plan.Accounts.ToDictionary(a => a.Id, a => a.OpeningCents);
        var points = new List<MonthPoint> { Point(plan, plan.Start, balances, default) };
        var counting = new CashFlow(plan);
        var next = 0;
        for (var number = plan.Start.DayNumber; number <= plan.End.DayNumber;)
        {
            var from = DateOnly.FromDayNumber(number);
            var monthEnd = new DateOnly(from.Year, from.Month, DateTime.DaysInMonth(from.Year, from.Month));
            var close = monthEnd < plan.End ? monthEnd : plan.End;

            var sums = default(Sums);
            for (; next < result.Events.Count && result.Events[next].Date <= close; next++)
            {
                var e = result.Events[next];
                balances[e.AccountId] = e.BalanceAfterCents;
                sums = Add(sums, e, counting.Of(e));
            }

            points.Add(Point(plan, close, balances, sums));
            number = close.DayNumber + 1;
        }

        return points;
    }

    private static MonthPoint Point(Plan plan, DateOnly date, Dictionary<Guid, long> balances, Sums sums)
    {
        var (assets, debts) = (0L, 0L);
        var people = plan.People.ToDictionary(p => p.Id, _ => 0L);
        foreach (var account in plan.Accounts)
        {
            var balance = balances[account.Id];
            if (balance > 0) assets += balance;
            else debts -= balance;
            foreach (var (person, part) in Shares.Split(balance, account.Owners)) people[person] = people.GetValueOrDefault(person) + part;
        }

        return new(date, new Dictionary<Guid, long>(balances), assets, debts, assets - debts, sums.In, sums.Out, sums.Charged, sums.Earned, people, sums.OneOff);
    }

    private static Sums Add(Sums sums, Event e, CashFlowKind counted)
    {
        if (e.Kind == EventKind.InterestCharged) sums = sums with { Charged = sums.Charged - e.AmountCents };
        if (e.Kind == EventKind.InterestEarned) sums = sums with { Earned = sums.Earned + e.AmountCents };
        return counted switch
        {
            CashFlowKind.In => sums with { In = sums.In + e.AmountCents },
            CashFlowKind.Out => sums with { Out = sums.Out - e.AmountCents },
            CashFlowKind.OneOff => sums with { OneOff = sums.OneOff + e.AmountCents },
            _ => sums,
        };
    }

    private readonly record struct Sums(long In, long Out, long OneOff, long Charged, long Earned);
}

/// <summary>Which figure of a <see cref="MonthPoint"/> an event is part of.</summary>
public enum CashFlowKind { None, In, Out, OneOff }

/// <summary>Sorts events into money in, money out and one-off, as <see cref="MonthPoint"/> defines them.</summary>
public sealed class CashFlow(Plan plan)
{
    private readonly Dictionary<Guid, PlanAccount> _accounts = plan.Accounts.ToDictionary(a => a.Id);

    // The parts of a flow that a change split share its id and accounts.
    private readonly Dictionary<Guid, Flow> _transfers = plan.Flows.Where(f => f.Kind == FlowKind.Transfer).DistinctBy(f => f.Id).ToDictionary(f => f.Id);

    /// <summary>An event's amount is added to money in and one-off, and taken from money out.</summary>
    public CashFlowKind Of(Event e)
    {
        var type = _accounts[e.AccountId].Type;
        if (!Counts(type)) return CashFlowKind.None;
        if (e.Kind is EventKind.TransferOut or EventKind.TransferIn or EventKind.Repayment or EventKind.CardPayment)
        {
            var (other, once) = OtherSide(e);
            if (Counts(_accounts[other].Type)) return CashFlowKind.None;
            if (once) return CashFlowKind.OneOff;
            return e.AmountCents > 0 ? CashFlowKind.In : CashFlowKind.Out;
        }

        // Money back on a card is less spent, not more earned.
        return e.AmountCents > 0 && type != AccountType.Card ? CashFlowKind.In : CashFlowKind.Out;
    }

    /// <summary>Cash and cards together: what a card pays for has left the household, though the cash follows later.</summary>
    private static bool Counts(AccountType type) => type.HoldsCash() || type == AccountType.Card;

    private (Guid Account, bool Once) OtherSide(Event e)
    {
        if (e.OtherAccountId is { } stated) return (stated, false);
        if (e.Source == SourceKind.Flow)
        {
            var flow = _transfers[e.SourceId];
            return (e.Kind == EventKind.TransferOut ? flow.ToAccount!.Value : flow.Account, flow.Schedule.Frequency == Frequency.Once);
        }

        // A repayment: its source is the loan or card, which the money goes to from the account it is paid from.
        return (e.Kind == EventKind.TransferOut ? e.SourceId : _accounts[e.SourceId].Terms!.MovesMoneyWith.First(), false);
    }
}
