using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

public class ForecasterTests
{
    /// <summary>Section T of the figures script.</summary>
    private static readonly Plan January = Of(D(2027, 1, 1), D(2027, 1, 31), Account(Cash, AccountType.Cash, 500000)) with
    {
        Flows =
        [
            Flow(FlowKind.Income, 345077, new(Frequency.Fortnightly, D(2027, 1, 7)), id: 101),
            Flow(FlowKind.Bill, 8900, Monthly(D(2027, 1, 12)), id: 102),
        ],
        Spending = [new(Id(103), "Groceries", Cash, 37000, Indexation.None)],
    };

    [Fact]
    public void One_everyday_account_through_January()
    {
        var result = Forecaster.Run(January);

        Assert.Equal([468285, 808077, 772748, 1017396],
            new[] { 6, 7, 12, 31 }.Select(day => result.BalanceOn(Cash, D(2027, 1, day))));
        AssertAddsUp(result);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Events_of_a_day_are_in_step_order()
    {
        var day = D(2027, 1, 4);
        // Listed backwards, so it isn't the plan's order that decides.
        var plan = Of(day, day, Account(Cash, AccountType.Cash, 500000), Account(Other, AccountType.Savings, 0)) with
        {
            Flows =
            [
                Flow(FlowKind.Bill, 100, Once(day), id: 101),
                Flow(FlowKind.Transfer, 200, Once(day), to: Other, id: 102),
                Flow(FlowKind.Income, 300, Once(day), id: 103),
            ],
            Spending = [new(Id(104), "Groceries", Cash, 700)],
        };

        var result = Forecaster.Run(plan);

        Assert.Equal([EventKind.IncomeIn, EventKind.TransferOut, EventKind.TransferIn, EventKind.BillOut, EventKind.Spending],
            result.Events.Select(e => e.Kind));
        Assert.Equal([300, -200, 200, -100, -100], result.Events.Select(e => e.AmountCents));
        Assert.Equal([SourceKind.Flow, SourceKind.Flow, SourceKind.Flow, SourceKind.Flow, SourceKind.Spending], result.Events.Select(e => e.Source));
        Assert.Equal([Id(103), Id(102), Id(102), Id(101), Id(104)], result.Events.Select(e => e.SourceId));
        AssertAddsUp(result);
    }

    /// <summary>$70 a week with twice as much a day in January and less in the rest. A change is to the amount, and leaves what the months are to each other.</summary>
    [Fact]
    public void Spending_can_differ_by_month()
    {
        int[] months = [20_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000, 9_000];
        var plan = Of(D(2027, 1, 1), D(2027, 12, 31), Account(Cash, AccountType.Cash, 100_000_000)) with { Spending = [new(Id(103), "Everything", Cash, 70_00, Indexation.None, Months: months)] };

        var result = Forecaster.Run(plan);

        Assert.Equal((-140_00, -63_00), (Spent(result, D(2027, 1, 4)), Spent(result, D(2027, 3, 1))));
        // What is told of it is the amount, which is what a what-if changes.
        Assert.Equal(70_00, Assert.Single(result.Spending).WeeklyCents);
        var half = Forecaster.Run(ScenarioApplier.Apply(plan, [new ChangeSpending(Id(300), null, D(2027, 1, 1), null, null, 5_000)]).Plan);
        Assert.Equal((-70_00, -31_50), (Spent(half, D(2027, 1, 4)), Spent(half, D(2027, 3, 1))));
        var set = Forecaster.Run(ScenarioApplier.Apply(plan, [new ChangeSpending(Id(300), Id(103), D(2027, 1, 1), null, 100_00, null)]).Plan);
        Assert.Equal((-200_00, -90_00), (Spent(set, D(2027, 1, 4)), Spent(set, D(2027, 3, 1))));
        AssertAddsUp(set);

        static long Spent(ForecastResult of, DateOnly monday) => of.Events.Where(e => e.Kind == EventKind.Spending && e.Date >= monday && e.Date <= monday.AddDays(6)).Sum(e => e.AmountCents);
    }

    [Fact]
    public void Same_plan_twice_gives_equal_results()
    {
        var (one, two) = (Forecaster.Run(January), Forecaster.Run(January));

        Assert.Equal(one.Events, two.Events);
        Assert.Equal(one.Warnings, two.Warnings);
    }

    [Fact]
    public void Amounts_step_once_a_year_on_1_July()
    {
        var plan = Of(D(2027, 5, 1), D(2028, 7, 31), Account(Cash, AccountType.Cash, 100_000_000)) with
        {
            Flows =
            [
                Flow(FlowKind.Bill, 8900, Monthly(D(2027, 5, 12)), id: 101) with { Index = Indexation.Inflation },
                Flow(FlowKind.Bill, 345077, Monthly(D(2027, 5, 13)), id: 102) with { Index = Indexation.Wages },
                Flow(FlowKind.Bill, 10000, Monthly(D(2027, 5, 14)), id: 103) with { Index = Indexation.Own, OwnRateBp = -1000 },
                Flow(FlowKind.Bill, 10000, Monthly(D(2027, 5, 15)), id: 104),
            ],
            Spending = [new(Id(105), "Groceries", Cash, 37000)],
        };

        var result = Forecaster.Run(plan);

        long Bill(DateOnly date) => Assert.Single(result.On(date), e => e.Kind == EventKind.BillOut).AmountCents;
        Assert.Equal((-8900, -9123), (Bill(D(2027, 6, 12)), Bill(D(2027, 7, 12))));
        Assert.Equal((-345077, -355429), (Bill(D(2027, 6, 13)), Bill(D(2027, 7, 13))));
        Assert.Equal((-10000, -9000, -8100), (Bill(D(2027, 6, 14)), Bill(D(2027, 7, 14)), Bill(D(2028, 7, 14))));
        Assert.Equal(-10000, Bill(D(2028, 7, 15)));

        // Whole weeks, Monday to Sunday, either side of 1 July.
        long Week(DateOnly monday) => result.Events.Where(e => e.Kind == EventKind.Spending && e.Date >= monday && e.Date < monday.AddDays(7)).Sum(e => e.AmountCents);
        Assert.Equal((-37000, -37925), (Week(D(2027, 6, 21)), Week(D(2027, 7, 5))));
    }

    [Fact]
    public void Amounts_of_a_run_that_starts_on_1_July_are_already_that_years()
    {
        var plan = Of(D(2027, 7, 1), D(2027, 7, 31), Account(Cash, AccountType.Cash, 100000)) with
        {
            Flows = [Flow(FlowKind.Bill, 8900, Once(D(2027, 7, 12))) with { Index = Indexation.Inflation }],
        };

        Assert.Equal([-8900], Forecaster.Run(plan).Amounts(EventKind.BillOut));
    }

    // 8900 with a year's inflation is 9123 (figures script's Index), and with two 9351: 9123 + 228.075.
    [Theory]
    [InlineData("2027-07-01", 8900, 9123)]     // as at 1 July: not that day, but the next 1 July
    [InlineData("2027-06-30", 9123, 9351)]     // as at the day before: it steps the next day
    [InlineData(null, 9123, 9351)]             // as at the plan's start
    [InlineData("2026-06-30", 9351, 9585)]     // before the start: the 1 July between has already counted (9351 + 233.775)
    [InlineData("2029-01-01", 8900, 8900)]     // as at a later day: nothing before it
    public void An_amount_steps_on_each_1_July_after_the_date_it_is_as_at(string? asAt, long in2027, long in2028)
    {
        DateOnly? date = asAt is null ? null : DateOnly.Parse(asAt, System.Globalization.CultureInfo.InvariantCulture);
        var bill = Flow(FlowKind.Bill, 8900, new(Frequency.Yearly, D(2027, 7, 1))) with { Index = Indexation.Inflation, AmountAsAt = date };
        var plan = Of(D(2027, 1, 1), D(2028, 7, 9), Account(Cash, AccountType.Cash, 10_000_000)) with
        {
            Flows = [bill],
            Spending = [new(Id(105), "Groceries", Cash, 8900, AmountAsAt: date)],
        };

        var result = Forecaster.Run(plan);

        Assert.Equal([-in2027, -in2028], result.Amounts(EventKind.BillOut));
        long Week(DateOnly monday) => result.Events.Where(e => e.Kind == EventKind.Spending && e.Date >= monday && e.Date < monday.AddDays(7)).Sum(e => e.AmountCents);
        Assert.Equal((-in2027, -in2028), (Week(D(2027, 7, 5)), Week(D(2028, 7, 3))));
    }

    [Fact]
    public void A_spending_line_keeps_to_its_dates()
    {
        var plan = Of(D(2027, 1, 1), D(2027, 1, 31), Account(Cash, AccountType.Cash, 100000)) with
        {
            Spending = [new(Id(100), "Groceries", Cash, 700, From: D(2027, 1, 5), To: D(2027, 1, 7), ChangeId: Id(9))],
        };

        var events = Forecaster.Run(plan).Events;

        Assert.Equal([D(2027, 1, 5), D(2027, 1, 6), D(2027, 1, 7)], events.Select(e => e.Date));
        Assert.All(events, e => Assert.Equal(Id(9), e.ChangeId));
    }

    [Fact]
    public void A_shortfall_is_one_warning_for_the_days_it_lasts()
    {
        var plan = Of(D(2027, 2, 1), D(2027, 2, 28), Account(Cash, AccountType.Cash, 10000), Account(Other, AccountType.OtherDebt, -5000)) with
        {
            Flows =
            [
                Flow(FlowKind.Bill, 22050, Once(D(2027, 2, 3)), id: 101),
                Flow(FlowKind.Bill, 100, Once(D(2027, 2, 4)), id: 102),
                Flow(FlowKind.Income, 20000, Once(D(2027, 2, 5)), id: 103),
                Flow(FlowKind.Bill, 8000, Once(D(2027, 2, 28)), id: 104),
            ],
        };

        var result = Forecaster.Run(plan);

        Assert.Equal(-12050, result.BalanceOn(Cash, D(2027, 2, 3)));
        Assert.Equal([(D(2027, 2, 3), -12150L), (D(2027, 2, 28), -150L)], result.Warnings.Select(w => (w.Date, w.Cents)));
        Assert.All(result.Warnings, w => Assert.Equal((WarningKind.Shortfall, (Guid?)Cash), (w.Kind, w.AccountId)));
        Assert.Equal([-22050, -100, -8000], result.Amounts(EventKind.BillOut));
    }

    [Fact]
    public void A_day_that_dips_below_zero_but_closes_above_is_no_shortfall()
    {
        var plan = Of(D(2027, 2, 1), D(2027, 2, 1), Account(Cash, AccountType.Cash, 0), Account(Other, AccountType.Cash, 500)) with
        {
            Flows =
            [
                Flow(FlowKind.Transfer, 100, Once(D(2027, 2, 1)), Cash, Other, 101),
                Flow(FlowKind.Transfer, 100, Once(D(2027, 2, 1)), Other, Cash, 102),
            ],
        };

        Assert.Empty(Forecaster.Run(plan).Warnings);
    }

    [Fact]
    public void Balances_outside_the_run()
    {
        var result = Forecaster.Run(January);

        Assert.Equal(500000, result.BalanceOn(Cash, D(2026, 12, 31)));
        Assert.Equal(1017396, result.BalanceOn(Cash, D(2030, 1, 1)));
        Assert.Throws<ArgumentException>(() => result.BalanceOn(Other, D(2027, 1, 1)));
    }

    [Fact]
    public void A_broken_plan_says_what_is_wrong()
    {
        static void Refused(Plan plan, string expected) =>
            Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Forecaster.Run(plan)).Message);

        var transfer = Flow(FlowKind.Transfer, 100, Once(D(2027, 1, 5)), to: Other);
        Refused(January with { Flows = [transfer] }, "Transfer 100");
        Refused(January with { Flows = [transfer with { ToAccount = null }] }, "Transfer 100");
        Refused(January with { Flows = [Flow(FlowKind.Bill, 100, Once(D(2027, 1, 5)), Other)] }, "Bill 100");
        Refused(January with { Flows = [Flow(FlowKind.Bill, -1, Once(D(2027, 1, 5)))] }, "Bill 100");
        Refused(January with { Spending = [new(Id(1), "Groceries", Other, 100)] }, "Groceries");
        Refused(January with { End = D(2026, 12, 31) }, "ends before it starts");
        Refused(January with { Accounts = [.. January.Accounts, .. January.Accounts] }, "twice");
    }

    [Fact]
    public void Odd_but_sound_plans_run()
    {
        var leapDay = D(2028, 2, 29);
        AssertAddsUp(Forecaster.Run(January with { Start = leapDay, End = D(2032, 3, 1) }));
        Assert.Empty(Forecaster.Run(Of(leapDay, leapDay)).Events);
        var closed = Account(Cash, AccountType.Cash, 0, owners: []);
        Assert.Empty(Forecaster.Run(Of(leapDay, D(2029, 3, 1), closed) with { People = [] }).Events);
        Assert.Empty(Forecaster.Run(Of(DateOnly.MaxValue, DateOnly.MaxValue, closed)).Events);
    }

    /// <summary>
    /// Why What if works out the period and the thirty years each by itself: what is said of a run goes by where it ends. The cash here
    /// goes $10 further below zero each month.
    /// </summary>
    [Fact]
    public void A_shorter_run_is_not_the_start_of_a_longer_one()
    {
        Plan Until(DateOnly end) => Of(D(2027, 1, 1), end, Account(Cash, AccountType.Cash, 0)) with { Flows = [Flow(FlowKind.Bill, 10_00, Monthly(D(2027, 1, 5)))] };

        var (near, far) = (Forecaster.Run(Until(D(2027, 3, 31))), Forecaster.Run(Until(D(2027, 6, 30))));

        Assert.Equal(near.Events, far.Events.Take(near.Events.Count));
        Assert.Equal((-30_00L, D(2027, 1, 5)), near.Warnings.Where(w => w.Kind == WarningKind.Shortfall).Select(w => (w.Cents, w.Date)).Single());
        Assert.Equal((-60_00L, D(2027, 1, 5)), far.Warnings.Where(w => w.Kind == WarningKind.Shortfall).Select(w => (w.Cents, w.Date)).Single());
    }
}
