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
}
