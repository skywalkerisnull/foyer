using Prospera.Contracts.V1;
using Prospera.Forecasting;

namespace Prospera.Server.Forecasts;

/// <summary>
/// A run as the household sees it, or as one person does: then every amount is their share of the account it is on. Their share of
/// an event is how far it moves their share of the balance, so what they have always is what they began with and their events.
/// </summary>
internal sealed class ForecastView
{
    private readonly ForecastResult _result;
    private readonly Guid? _person;
    private readonly Dictionary<Guid, PlanAccount> _accounts;
    private readonly CashFlow _counting;

    /// <param name="everyAccount">For a person, the accounts that aren't theirs too, with nothing in them.</param>
    public ForecastView(ForecastResult result, Guid? person, bool everyAccount = false)
    {
        (_result, _person, _counting) = (result, person, new(result.Plan));
        Accounts = [.. result.Plan.Accounts.Where(a => person is null || everyAccount || a.Owners.Any(o => o.PersonId == person))];
        _accounts = Accounts.ToDictionary(a => a.Id);
        Loans = [.. result.Plan.Accounts.Where(a => a.Type == AccountType.Loan).Select(a => a.Id)];
    }

    public IReadOnlyList<PlanAccount> Accounts { get; }

    private HashSet<Guid> Loans { get; }

    public IEnumerable<TaxYearResult> TaxYears => _result.TaxYears.Where(y => _person is null || y.PersonId == _person);

    public IEnumerable<Warning> Warnings => _result.Warnings.Where(w => w.AccountId is not { } id || _accounts.ContainsKey(id));

    /// <summary>The events on these accounts, with the amounts shared.</summary>
    public IEnumerable<(Event Event, long Cents)> Events =>
        _result.Events.Where(e => _accounts.ContainsKey(e.AccountId)).Select(e => (e, Moved(_accounts[e.AccountId], e)));

    /// <summary>The least that the everyday, offset and savings accounts hold together at the close of a day, and the first day they do; null without any.</summary>
    public (long Cents, DateOnly On)? LowestCash()
    {
        var cash = Accounts.Where(a => a.Type is AccountType.Cash or AccountType.Offset or AccountType.Savings).ToDictionary(a => a.Id);
        if (cash.Count == 0) return null;
        return Comparison.LowestClose(_result.Plan.Start, cash.Values.Sum(a => Share(a, a.OpeningCents)), Events.Where(e => cash.ContainsKey(e.Event.AccountId)).Select(e => (e.Event.Date, e.Cents)));
    }

    /// <summary>
    /// The days whose contributions to the account a warning about the cap is of; null when they don't add up to its amount, because
    /// some went in before the start or somewhere else.
    /// </summary>
    public (DateOnly From, DateOnly To)? DaysOf(Warning warning)
    {
        if (warning.Kind != WarningKind.ConcessionalCapPassed || warning.AccountId is not { } account) return null;
        var (plan, year) = (_result.Plan, TaxTables.YearEndingFor(warning.Date));
        var (from, to) = (new DateOnly(year - 1, 7, 1), new DateOnly(year, 6, 30));
        if (from < plan.Start) from = plan.Start;
        if (to > plan.End) to = plan.End;
        var into = _accounts[account];
        var cents = _result.Events.Where(e => e.Kind == EventKind.SuperContribution && e.AccountId == account && e.Date >= from && e.Date <= to).Sum(e => Moved(into, e));
        return cents == warning.Cents ? (from, to) : null;
    }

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

    /// <summary>An account's balance at the close of the first day and of each day after it on which something happens.</summary>
    public IReadOnlyList<(DateOnly Date, long Cents)> Closes(Guid accountId)
    {
        var (account, start) = (_accounts[accountId], _result.Plan.Start);
        return [(start, Share(account, _result.BalanceOn(accountId, start))), .. _result.Events.Where(e => e.AccountId == accountId && e.Date > start).GroupBy(e => e.Date).Select(g => (g.Key, Share(account, g.Last().BalanceAfterCents)))];
    }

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
                switch (_counting.Of(e))
                {
                    case CashFlowKind.In: moneyIn += cents; break;
                    case CashFlowKind.Out: moneyOut -= cents; break;
                    case CashFlowKind.OneOff: oneOff += cents; break;
                }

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

    /// <summary>How far an event moves the balance as it is seen here.</summary>
    private long Moved(PlanAccount account, Event e) => _person is null ? e.AmountCents : Share(account, e.BalanceAfterCents) - Share(account, e.BalanceAfterCents - e.AmountCents);

    private long Share(PlanAccount account, long cents) => _person is { } person ? Shares.PartOf(person, cents, account.Owners) : cents;
}
