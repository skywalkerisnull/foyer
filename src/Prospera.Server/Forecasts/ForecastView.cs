using Prospera.Contracts.V1;
using Prospera.Forecasting;

namespace Prospera.Server.Forecasts;

/// <summary>
/// A run as the household sees it, or as one person does: then every amount is their share of the account it is on. Each event is
/// shared by itself, so a person's money in and out are what their events add up to.
/// </summary>
internal sealed class ForecastView
{
    private readonly ForecastResult _result;
    private readonly Guid? _person;
    private readonly Dictionary<Guid, PlanAccount> _accounts;
    private readonly CashFlow _counting;

    public ForecastView(ForecastResult result, Guid? person)
    {
        (_result, _person, _counting) = (result, person, new(result.Plan));
        Accounts = [.. result.Plan.Accounts.Where(a => person is null || a.Owners.Any(o => o.PersonId == person))];
        _accounts = Accounts.ToDictionary(a => a.Id);
        Loans = [.. result.Plan.Accounts.Where(a => a.Type == AccountType.Loan).Select(a => a.Id)];
    }

    public IReadOnlyList<PlanAccount> Accounts { get; }

    private HashSet<Guid> Loans { get; }

    public IEnumerable<TaxYearResult> TaxYears => _result.TaxYears.Where(y => _person is null || y.PersonId == _person);

    public IEnumerable<Warning> Warnings => _result.Warnings.Where(w => w.AccountId is not { } id || _accounts.ContainsKey(id));

    /// <summary>The events on these accounts, with the amounts shared.</summary>
    public IEnumerable<(Event Event, long Cents)> Events =>
        _result.Events.Where(e => _accounts.ContainsKey(e.AccountId)).Select(e => (e, Share(_accounts[e.AccountId], e.AmountCents)));

    /// <summary>Whether an event is one of those a figure adds up.</summary>
    public bool Counts(Event e, ForecastFigure figure) => figure switch
    {
        ForecastFigure.MoneyIn => _counting.Of(e) == CashFlowKind.In,
        ForecastFigure.MoneyOut => _counting.Of(e) == CashFlowKind.Out,
        ForecastFigure.OneOff => _counting.Of(e) == CashFlowKind.OneOff,
        ForecastFigure.InterestCharged => e.Kind == EventKind.InterestCharged,
        ForecastFigure.InterestEarned => e.Kind == EventKind.InterestEarned,
        _ => true,
    };

    /// <summary>The start as it opened, each month end, and the end: the same days as <see cref="MonthSeries"/>.</summary>
    public IEnumerable<ForecastPoint> Points()
    {
        var plan = _result.Plan;
        var balances = Accounts.ToDictionary(a => a.Id, a => a.OpeningCents);
        yield return Point(plan.Start, balances);
        using var events = Events.GetEnumerator();
        var more = events.MoveNext();
        for (var day = plan.Start; ; day = day.AddDays(1))
        {
            var monthEnd = new DateOnly(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
            day = monthEnd < plan.End ? monthEnd : plan.End;
            var (moneyIn, moneyOut, oneOff, repaid, charged, earned) = (0L, 0L, 0L, 0L, 0L, 0L);
            for (; more && events.Current.Event.Date <= day; more = events.MoveNext())
            {
                var (e, cents) = events.Current;
                balances[e.AccountId] = e.BalanceAfterCents;
                if (Counts(e, ForecastFigure.MoneyIn)) moneyIn += cents;
                if (Counts(e, ForecastFigure.MoneyOut)) moneyOut -= cents;
                if (Counts(e, ForecastFigure.OneOff)) oneOff += cents;
                if (IsRepayment(e)) repaid -= cents;
                if (Counts(e, ForecastFigure.InterestCharged)) charged -= cents;
                if (Counts(e, ForecastFigure.InterestEarned)) earned += cents;
            }

            var point = Point(day, balances);
            (point.MoneyInCents, point.MoneyOutCents, point.LoanRepaymentsCents) = (moneyIn, moneyOut, repaid);
            (point.InterestChargedCents, point.InterestEarnedCents) = (charged, earned);
            point.OneOffCents = oneOff;
            yield return point;
            if (day == plan.End) yield break;
        }
    }

    /// <summary>A loan's repayment leaving the account it is paid from.</summary>
    private bool IsRepayment(Event e) => e is { Kind: EventKind.TransferOut, Source: SourceKind.Account } && Loans.Contains(e.SourceId);

    private ForecastPoint Point(DateOnly date, Dictionary<Guid, long> balances)
    {
        var point = new ForecastPoint { Date = new() { Year = date.Year, Month = date.Month, Day = date.Day } };
        foreach (var account in Accounts)
        {
            var balance = Share(account, balances[account.Id]);
            point.BalancesCents.Add(balance);
            if (balance > 0) point.AssetsCents += balance;
            else point.DebtsCents -= balance;
        }

        point.NetWorthCents = point.AssetsCents - point.DebtsCents;
        return point;
    }

    private long Share(PlanAccount account, long cents) => _person is { } person ? Shares.Split(cents, account.Owners).GetValueOrDefault(person) : cents;
}
