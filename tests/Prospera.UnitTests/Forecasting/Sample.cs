using Prospera.Forecasting;

namespace Prospera.UnitTests.Forecasting;

/// <summary>Short ways to write a plan.</summary>
internal static class Sample
{
    public static readonly Guid Ann = Id(0xa1);
    public static readonly Guid Ben = Id(0xb2);
    public static readonly Guid Cash = Id(1);
    public static readonly Guid Loan = Id(2);
    public static readonly Guid Other = Id(3);

    public static readonly IReadOnlyList<PlanPerson> People = [new(Ann, "Ann", 1), new(Ben, "Ben", 2)];
    public static readonly IReadOnlyList<Owner> AnnOnly = [new(Ann, 10_000, 1)];
    public static readonly IReadOnlyList<Owner> BenOnly = [new(Ben, 10_000, 2)];
    public static readonly IReadOnlyList<Owner> Halves = [new(Ann, 5_000, 1), new(Ben, 5_000, 2)];

    /// <summary>When prices and pay rise unless a household chose otherwise.</summary>
    public static readonly YearDay July = new(7, 1);

    public static Guid Id(int number) => new(number, 0, 0, new byte[8]);

    public static DateOnly D(int year, int month, int day) => new(year, month, day);

    public static Schedule Monthly(DateOnly first) => new(Frequency.Monthly, first);

    public static Schedule Once(DateOnly on) => new(Frequency.Once, on);

    public static PlanAccount Account(Guid id, AccountType type, long opening, AccountTerms? terms = null, IReadOnlyList<Owner>? owners = null) =>
        new(id, $"{type} {id.ToString()[7]}", type, opening, owners ?? AnnOnly, terms);

    public static Plan Of(DateOnly start, DateOnly end, params PlanAccount[] accounts) =>
        new(start, end, People, accounts, [], [], [], [], new(July));

    public static Flow Flow(FlowKind kind, long cents, Schedule schedule, Guid? account = null, Guid? to = null, int id = 100) =>
        new(Id(id), $"{kind} {id}", kind, account ?? Cash, to, cents, schedule);

    public static IEnumerable<Event> On(this ForecastResult result, DateOnly date, Guid? account = null) =>
        result.Events.Where(e => e.Date == date && (account is null || e.AccountId == account));

    public static IEnumerable<long> Amounts(this ForecastResult result, EventKind kind, Guid? account = null) =>
        result.Events.Where(e => e.Kind == kind && (account is null || e.AccountId == account)).Select(e => e.AmountCents);

    /// <summary>Checks that every balance on every day is its opening balance plus its events, and that the events are in order.</summary>
    public static void AssertAddsUp(ForecastResult result)
    {
        var balances = result.Plan.Accounts.ToDictionary(a => a.Id, a => a.OpeningCents);
        var events = result.Events.GroupBy(e => e.Date).ToDictionary(g => g.Key, g => g.ToList());
        for (var day = result.Plan.Start; day <= result.Plan.End; day = day.AddDays(1))
        {
            foreach (var e in events.GetValueOrDefault(day, [])) Assert.Equal(balances[e.AccountId] += e.AmountCents, e.BalanceAfterCents);
            foreach (var (account, balance) in balances) Assert.Equal(balance, result.BalanceOn(account, day));
        }

        Assert.Equal(Enumerable.Range(0, result.Events.Count), result.Events.Select(e => e.Sequence));
        Assert.Equal(result.Events.OrderBy(e => e.Date), result.Events);
        Assert.DoesNotContain(result.Events, e => e.AmountCents == 0);
    }
}
