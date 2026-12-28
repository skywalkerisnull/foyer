using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>What a scenario does to the money left over a week. The expected figures are worked out by hand, beside each.</summary>
public class MoneyChangeTests
{
    private static readonly DateOnly Start = D(2027, 1, 1);

    private static Plan Year(params PlanAccount[] accounts) => Of(Start, D(2027, 12, 31), accounts.Length > 0 ? accounts : [Account(Cash, AccountType.Cash, 1_000_000)]);

    private static (MoneyChange Change, ForecastResult Before, ForecastResult After) Try(Plan plan, params Change[] changes)
    {
        var applied = ScenarioApplier.Apply(plan, changes);
        Assert.Empty(applied.LeftOut);
        var (before, after) = (Forecaster.Run(plan), Forecaster.Run(applied.Plan));
        var change = MoneyChange.Between(new(before), new(after), Comparison.SparedByDay(before, after));
        AssertWhole(change, before, after);
        return (change, before, after);
    }

    /// <summary>The stretches cover every day once, and with the rest they come to the money in, money out and one-off of the month ends.</summary>
    private static void AssertWhole(MoneyChange change, ForecastResult before, ForecastResult after)
    {
        Assert.Equal((before.Plan.Start, before.Plan.End), (change.Stretches[0].From, change.Stretches[^1].To));
        Assert.All(change.Stretches.Zip(change.Stretches.Skip(1)), s => Assert.Equal(s.First.To.AddDays(1), s.Second.From));
        Assert.All(change.Stretches, s => Assert.Equal((s.DifferenceCents, s.SparedCents), (s.ByPerson.Sum(p => p.Cents), s.ByPerson.Sum(p => p.Spared))));
        static long Flow(ForecastResult result) => MonthSeries.From(result).Sum(m => m.MoneyInCents - m.MoneyOutCents + m.OneOffCents);
        Assert.Equal(Flow(after) - Flow(before), change.Stretches.Sum(s => s.DifferenceCents) + change.Once.Sum(o => o.Cents) + change.TaxCents);
    }

    private static AddFlow Bill(long cents, Schedule schedule, int id = 201) => new(Id(id), Flow(FlowKind.Bill, cents, schedule, id: id));

    private static Schedule Weekly(DateOnly first, DateOnly? last = null) => new(Frequency.Weekly, first, last);

    [Fact]
    public void A_change_that_ends_is_an_average_while_it_lasts_only()
    {
        // Mondays from 1 March to 23 August are 26: 26 weeks at $50.
        var (change, _, _) = Try(Year() with { Spending = [new(Id(9), "Food", Cash, 70_00, Indexation.None)] }, Bill(50_00, Weekly(D(2027, 3, 1), D(2027, 8, 29))));

        Assert.Equal([(Start, 0L), (D(2027, 3, 1), -1_300_00L), (D(2027, 8, 30), 0L)], change.Stretches.Select(s => (s.From, s.DifferenceCents)));
        var during = change.Stretches[1];
        Assert.Equal((182, false, -50_00, -120_00), (during.Days, during.IsShort, during.Weekly(during.DifferenceCents), during.Weekly(during.LeftCents)));
        Assert.Equal((0, 0), (change.Once.Count, change.TaxCents));
    }

    [Fact]
    public void A_few_weeks_are_told_in_all_and_not_spread_over_the_rest()
    {
        var (change, _, _) = Try(Year(), Bill(50_00, Weekly(D(2027, 3, 1), D(2027, 3, 21))));

        Assert.Equal([0L, -150_00L, 0L], change.Stretches.Select(s => s.DifferenceCents));
        Assert.Equal((21, true), (change.Stretches[1].Days, change.Stretches[1].IsShort));
    }

    [Fact]
    public void What_moves_once_is_kept_out_of_the_weeks()
    {
        var plan = Year(Account(Cash, AccountType.Cash, 1_000_000), Account(Other, AccountType.Shares, 0));

        var (change, _, _) = Try(plan, new OneOff(Id(300), D(2027, 5, 3), Cash, null, 4_000_00, "Roof"), new OneOff(Id(301), D(2027, 2, 1), Cash, Other, 1_000_00, "Into shares"),
            new OneOff(Id(302), D(2027, 6, 1), null, Cash, 500_00, "Sold the bike"));

        Assert.All(change.Stretches, s => Assert.Equal(0, s.DifferenceCents));
        Assert.Equal([new("Into shares", D(2027, 2, 1), -1_000_00), new("Roof", D(2027, 5, 3), -4_000_00), new("Sold the bike", D(2027, 6, 1), 500_00)], change.Once);
    }

    [Fact]
    public void Nothing_changed_is_one_stretch_with_what_is_left_over()
    {
        // 53 Fridays at $100, over 365 days.
        var plan = Year() with { Flows = [Flow(FlowKind.Income, 100_00, Weekly(Start))] };

        var whole = Assert.Single(Try(plan).Change.Stretches);

        Assert.Equal((0, 5_300_00, 101_64), (whole.DifferenceCents, whole.LeftCents, whole.Weekly(whole.LeftCents)));
    }

    [Fact]
    public void A_loan_paid_off_sooner_costs_more_at_first_and_frees_its_repayment_after()
    {
        // $12,000 without interest, $1,000 each month from 1 February: gone on 1 January 2028. At $2,000 from March, on 1 August:
        // 1 + 5 x 2 + 1.
        var terms = new LoanTerms([new(Start, 0)], RepaymentType.PrincipalAndInterest, null, D(2028, 1, 1), Monthly(D(2027, 2, 1)), 0, Cash, []);
        var plan = Of(Start, D(2028, 12, 31), Account(Cash, AccountType.Cash, 5_000_000), Account(Loan, AccountType.Loan, -12_000_00, terms));

        var (change, _, _) = Try(plan, new SetRepayment(Id(300), Loan, D(2027, 3, 1), 2_000_00, null));

        Assert.Equal([(Start, 0L), (D(2027, 3, 1), -5_000_00L), (D(2027, 8, 2), 5_000_00L), (D(2028, 1, 2), 0L)], change.Stretches.Select(s => (s.From, s.DifferenceCents)));
        // 154 days are 22 weeks.
        Assert.Equal(-227_27, change.Stretches[1].Weekly(change.Stretches[1].DifferenceCents));
    }

    [Fact]
    public void What_an_envelope_spends_less_is_told_beside_the_difference()
    {
        // $1,000 a month is $230.77 a week and $1,200 is $276.93, so the envelope spends $46.16 a week less.
        var terms = new LoanTerms([new(Start, 0)], RepaymentType.PrincipalAndInterest, null, D(2047, 1, 1), Monthly(D(2027, 2, 1)), 1_000_00, Cash, []);
        var plan = Year(Account(Cash, AccountType.Cash, 5_000_000), Account(Loan, AccountType.Loan, -100_000_00, terms)) with
        {
            Spending = [new(Id(9), "Housing", Cash, 500_00, Indexation.None, Repays: new([Loan]))],
        };

        var (change, before, after) = Try(plan, new SetRepayment(Id(300), Loan, D(2027, 3, 1), 1_200_00, null));

        var since = change.Stretches[^1];
        Assert.Equal((D(2027, 3, 1), 46_16), (since.From, since.Weekly(since.SparedCents)));
        // Ten repayments of $200 more, which the envelope makes up for but for rounding.
        Assert.Equal(since.SparedCents - 2_000_00, since.DifferenceCents);
        // All of the $2,000 is gone from what there is to spend or save, and nothing else is spent less.
        Assert.Equal((-2_000_00, 0), (since.ToUseCents, since.CutCents));
        Assert.Equal(Assert.Single(Comparison.Spared(before, after)).Cents, change.Stretches.Sum(s => s.SparedCents));
    }

    [Fact]
    public void Changes_a_few_days_apart_are_one_stretch()
    {
        var (change, _, _) = Try(Year(), Bill(70_00, Weekly(D(2027, 3, 1))), Bill(30_00, Monthly(D(2027, 3, 10)), 202));

        // 44 Mondays and 10 months.
        Assert.Equal([(Start, 0L), (D(2027, 3, 1), -3_380_00L)], change.Stretches.Select(s => (s.From, s.DifferenceCents)));
    }

    [Fact]
    public void Each_persons_part_is_their_share_of_the_account()
    {
        var plan = Year(Account(Cash, AccountType.Cash, 1_000_000, owners: Halves), Account(Other, AccountType.Cash, 1_000_000, owners: BenOnly));

        var (change, _, _) = Try(plan, Bill(50_00, Weekly(D(2027, 3, 1), D(2027, 8, 29))), new AddFlow(Id(202), Flow(FlowKind.Bill, 10_00, Weekly(D(2027, 3, 1), D(2027, 8, 29)), Other, id: 202)));

        Assert.Equal([(Ann, -650_00L, 0L), (Ben, -910_00L, 0L)], change.Stretches[1].ByPerson);
    }

    [Fact]
    public void A_difference_that_grows_has_its_first_and_last_year()
    {
        // $100 a week that rises 10% each 1 July: $110, $121, $133.10.
        var plan = Of(Start, D(2029, 12, 31), Account(Cash, AccountType.Cash, 5_000_000)) with { Spending = [new(Id(9), "Food", Cash, 100_00)], Assumptions = new(July, InflationBp: 0) };

        var whole = Assert.Single(Try(plan, new SetAssumption(Id(300), AssumptionKey.Inflation, 1_000)).Change.Stretches);

        // 184 days of 365 at $10; then 181 days at $21 and 184 at $33.10. Day parts round to a cent or two.
        Assert.InRange(whole.FirstYear!.DifferenceCents, -5_06, -5_02);
        Assert.InRange(whole.LastYear!.DifferenceCents, -27_12, -27_08);
    }

    [Fact]
    public void Tax_that_is_settled_is_apart()
    {
        var pay = new Pay(Id(50), Ann, "Salary", Cash, 92_000_00, Monthly(D(2027, 1, 15)), 6_000_00);

        var (change, before, after) = Try(Of(Start, D(2028, 12, 31), Account(Cash, AccountType.Cash, 5_000_000)) with { Pays = [pay] }, new ChangePay(Id(300), pay.Id, D(2027, 3, 1), D(2027, 8, 31), null, 0));

        // Four pays of $6,000 are missed, and two of $6,180 after wages rise by 3% in July. What the tax office gives back for it comes later, and isn't "more a week" then.
        Assert.Equal([0L, -36_360_00L, 0L], change.Stretches.Select(s => s.DifferenceCents));
        Assert.Equal(Comparison.Summarise(before, before).TaxSettledCents - Comparison.Summarise(before, after).TaxSettledCents, change.TaxCents);
        Assert.NotEqual(0, change.TaxCents);
    }

    [Fact]
    public void Accounts_below_zero_say_since_when_how_low_and_for_how_long()
    {
        // $100, less $150 on the 5th, and $100 more on the 9th: -$50 for four days. Then -$30 from the 20th for twelve.
        var plan = Of(Start, D(2027, 1, 31), Account(Cash, AccountType.Cash, 100_00), Account(Other, AccountType.Savings, 100_00), Account(Loan, AccountType.Loan, -100_00)) with
        {
            Flows =
            [
                Flow(FlowKind.Bill, 150_00, Once(D(2027, 1, 5)), id: 101), Flow(FlowKind.Income, 100_00, Once(D(2027, 1, 9)), id: 102), Flow(FlowKind.Bill, 80_00, Once(D(2027, 1, 20)), id: 103),
            ],
        };
        var result = Forecaster.Run(plan);

        var below = Assert.Single(Comparison.BelowZero(result));

        Assert.Equal((Cash, D(2027, 1, 5), -50_00L, D(2027, 1, 5), 16), (below.Account, below.From, below.LowestCents, below.LowestOn, below.Days));
        var warned = result.Warnings.Where(w => w.Kind == WarningKind.Shortfall).ToList();
        Assert.Equal((below.From, below.LowestCents), (warned.Min(w => w.Date), warned.Min(w => w.Cents)));
        // One that opens below zero is there from the first day.
        var opened = Assert.Single(Comparison.BelowZero(Forecaster.Run(Of(Start, D(2027, 1, 31), Account(Cash, AccountType.Cash, -1_00)))));
        Assert.Equal((Start, -1_00L, Start, 31), (opened.From, opened.LowestCents, opened.LowestOn, opened.Days));
    }
}
