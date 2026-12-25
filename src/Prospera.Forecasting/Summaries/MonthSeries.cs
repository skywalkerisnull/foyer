namespace Prospera.Forecasting;

/// <summary>Where everything stands at the close of a day, and what happened since the point before.</summary>
/// <param name="AssetsCents">The balances above zero.</param>
/// <param name="DebtsCents">The balances below zero, as a positive amount.</param>
/// <param name="MoneyInCents">Pays, other income, savings interest, dividends and tax refunds. Moves between accounts are left out.</param>
/// <param name="MoneyOutCents">Bills, spending and tax bills. Repayments are moves between accounts, so they are left out.</param>
/// <param name="InterestChargedCents">On loans and cards. It adds to a debt, and isn't in money out.</param>
/// <param name="InterestEarnedCents">On savings; also in money in.</param>
/// <param name="NetWorthByPerson">Each owner's part. The parts add up to the household's.</param>
public sealed record MonthPoint(DateOnly Date, IReadOnlyDictionary<Guid, long> Balances, long AssetsCents, long DebtsCents, long NetWorthCents,
    long MoneyInCents, long MoneyOutCents, long InterestChargedCents, long InterestEarnedCents, IReadOnlyDictionary<Guid, long> NetWorthByPerson);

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
                sums = sums.With(e);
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

        return new(date, new Dictionary<Guid, long>(balances), assets, debts, assets - debts, sums.In, sums.Out, sums.Charged, sums.Earned, people);
    }

    private readonly record struct Sums(long In, long Out, long Charged, long Earned)
    {
        public Sums With(Event e) => e.Kind switch
        {
            EventKind.PayIn or EventKind.IncomeIn or EventKind.DividendIn or EventKind.TaxRefund => this with { In = In + e.AmountCents },
            EventKind.InterestEarned => this with { In = In + e.AmountCents, Earned = Earned + e.AmountCents },
            EventKind.BillOut or EventKind.Spending or EventKind.TaxBill => this with { Out = Out - e.AmountCents },
            EventKind.InterestCharged => this with { Charged = Charged - e.AmountCents },
            _ => this,
        };
    }
}
