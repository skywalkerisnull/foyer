using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Forecasts;
using static Prospera.UnitTests.Forecasting.Sample;
using AccountType = Prospera.Forecasting.AccountType;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests.Forecasting;

public class ForecastViewTests
{
    private static readonly DateOnly Start = D(2027, 1, 1);

    /// <summary>A joint account and one of Ann's, with odd amounts in and out of both and between them.</summary>
    private static readonly ForecastResult Result = Forecaster.Run(
        Of(Start, D(2027, 12, 31), Account(Cash, AccountType.Cash, 10001, owners: Halves), Account(Other, AccountType.Savings, 333),
            Account(Loan, AccountType.OtherDebt, -7, owners: [new(Ann, 3333, 1), new(Ben, 6667, 2)])) with
        {
            Flows =
            [
                Flow(FlowKind.Income, 101, new(Frequency.Weekly, D(2027, 1, 4))), Flow(FlowKind.Bill, 33, new(Frequency.Fortnightly, D(2027, 1, 5)), id: 101),
                Flow(FlowKind.Transfer, 7, Monthly(D(2027, 1, 6)), to: Other, id: 102), Flow(FlowKind.Bill, 11, Monthly(D(2027, 1, 7)), Loan, id: 103),
            ],
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_accounts_events_add_up_to_its_balance_for_a_person_too(bool ann)
    {
        var view = new ForecastView(Result, ann ? Ann : Ben);
        var points = view.Points().ToList();

        foreach (var (at, account) in view.Accounts.Index())
        {
            foreach (var point in points.Skip(1))
            {
                var on = new DateOnly(point.Date.Year, point.Date.Month, point.Date.Day);
                Assert.Equal(point.BalancesCents[at], points[0].BalancesCents[at] + view.Events.Where(e => e.Event.AccountId == account.Id && e.Event.Date <= on).Sum(e => e.Cents));
            }
        }
    }

    [Fact]
    public void Two_people_add_up_to_the_household_event_by_event()
    {
        var (both, ann, ben) = (new ForecastView(Result, null), new ForecastView(Result, Ann), new ForecastView(Result, Ben));
        var parts = ann.Events.Concat(ben.Events).ToLookup(e => e.Event.Sequence, e => e.Cents);
        Assert.All(both.Events, e => Assert.Equal(e.Cents, parts[e.Event.Sequence].Sum()));
        Assert.Equal(both.Points().Select(p => p.MoneyInCents), ann.Points().Zip(ben.Points(), (a, b) => a.MoneyInCents + b.MoneyInCents));
        Assert.Equal(both.Points().Select(p => p.MoneyOutCents), ann.Points().Zip(ben.Points(), (a, b) => a.MoneyOutCents + b.MoneyOutCents));
    }

    /// <summary>
    /// Three people, worked out by hand. A joint account of Ann's and Ben's with $100.01, one that is 30% Ann's and 70% Ben's with $1.01,
    /// one each of their own, and a debt of $1.00 that all three share.
    /// </summary>
    [Fact]
    public void Each_persons_part_is_right_to_the_cent()
    {
        var (cal, shared, debt, bens) = (Id(0xc3), Id(4), Id(5), Id(6));
        var plan = Of(Start, D(2027, 2, 28), Account(Cash, AccountType.Cash, 10001, owners: Halves), Account(Other, AccountType.Cash, 5000),
            Account(shared, AccountType.Savings, 101, owners: [new(Ann, 3000, 1), new(Ben, 7000, 2)]), Account(debt, AccountType.OtherDebt, -100, owners: [new(Ann, 3334, 1), new(Ben, 3333, 2), new(cal, 3333, 3)]),
            Account(bens, AccountType.Cash, 0, owners: BenOnly)) with
        {
            People = [.. People, new(cal, "Cal", 3)],
            Flows =
            [
                Flow(FlowKind.Income, 101, Once(D(2027, 1, 5))), Flow(FlowKind.Bill, 33, Once(D(2027, 1, 10)), id: 101), Flow(FlowKind.Transfer, 1001, Once(D(2027, 1, 15)), Other, bens, 102),
                Flow(FlowKind.Bill, 11, Once(D(2027, 1, 20)), shared, id: 103), Flow(FlowKind.Income, 777, Once(D(2027, 2, 3)), bens, id: 104),
            ],
        };
        var result = Forecaster.Run(plan);
        var both = new ForecastView(result, null).Points().ToList();
        var parts = new[] { Ann, Ben, cal }.Select(p => new ForecastView(result, p, everyAccount: true).Points().ToList()).ToList();

        // $1.01 into halves takes 5001 and 5000 to 5051 each; 33 cents out leaves 5035 and 5034. 11 cents out of the 30/70 one takes
        // 30 and 71 to 27 and 63. The $10.01 that Ann moves to Ben is in their balances, and is nobody's money in or out.
        Assert.Equal([(50, 19), (51, 25), (0, 0)], parts.Select(p => (p[1].MoneyInCents, p[1].MoneyOutCents)));
        Assert.Equal((101, 44), (both[1].MoneyInCents, both[1].MoneyOutCents));
        Assert.Equal([[5035, 3999, 27, -34, 0], [5034, 0, 63, -33, 1001], [0, 0, 0, -33, 0]], parts.Select(p => p[1].BalancesCents.ToArray()));
        Assert.Equal([9027, 6065, -33], parts.Select(p => p[1].NetWorthCents));
        Assert.Equal(15059, both[1].NetWorthCents);
        // In February only Ben is paid.
        Assert.Equal([(0, 0), (777, 0), (0, 0)], parts.Select(p => (p[2].MoneyInCents, p[2].MoneyOutCents)));
        AssertPartsAddUp(both, parts);
    }

    [Theory]
    [InlineData(5000)]
    [InlineData(3000)]
    [InlineData(3333)]
    [InlineData(1)]
    public void Two_peoples_parts_add_up_in_every_month(int anns)
    {
        IReadOnlyList<Owner> owners = [new(Ann, anns, 1), new(Ben, 10_000 - anns, 2)];
        var result = Forecaster.Run(Result.Plan with { Accounts = [.. Result.Plan.Accounts.Select(a => a.Id == Other ? a : a with { Owners = owners })] });

        AssertPartsAddUp([.. new ForecastView(result, null).Points()], [.. new[] { Ann, Ben }.Select(p => new ForecastView(result, p, everyAccount: true).Points().ToList())]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(-10_001)]
    [InlineData(long.MaxValue)]
    public void One_persons_part_is_the_one_they_get_in_a_split(long cents)
    {
        IReadOnlyList<Owner> thirds = [new(Ann, 3333, 1), new(Ben, 3334, 2), new(Id(0xc3), 3333, 3)];
        foreach (var owners in new[] { thirds, Halves, AnnOnly, [] })
        {
            var split = Shares.Split(cents, owners);
            Assert.All(new[] { Ann, Ben, Id(0xc3) }, p => Assert.Equal(split.GetValueOrDefault(p), Shares.PartOf(p, cents, owners)));
        }
    }

    private static void AssertPartsAddUp(List<ForecastPoint> both, List<List<ForecastPoint>> parts)
    {
        Func<ForecastPoint, long>[] figures = [p => p.MoneyInCents, p => p.MoneyOutCents, p => p.OneOffCents, p => p.LoanRepaymentsCents, p => p.InterestChargedCents, p => p.InterestEarnedCents, p => p.AssetsCents, p => p.DebtsCents, p => p.NetWorthCents];
        foreach (var (at, point) in both.Index())
        {
            Assert.All(parts, p => Assert.Equal(point.Date, p[at].Date));
            Assert.All(figures, figure => Assert.Equal(figure(point), parts.Sum(p => figure(p[at]))));
            Assert.Equal(point.BalancesCents, Enumerable.Range(0, point.BalancesCents.Count).Select(i => parts.Sum(p => p[at].BalancesCents[i])));
        }
    }
}
