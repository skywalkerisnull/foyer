using Prospera.DemoData;

namespace Prospera.UnitTests.DemoData;

public class HouseholdTests
{
    private const ulong Seed = 20261225;
    private static readonly DateOnly Christmas = new(2026, 12, 25);

    private static Household Build(DateOnly today, ulong seed = Seed) => HouseholdBuilder.Build(seed, today, "Alex", "Sam");

    [Fact]
    public void SplitMix64_gives_its_published_sequence()
    {
        var random = new SplitMix64(1234567);

        Assert.Equal([6457827717110365317UL, 3203168211198807973UL, 9817491932198370423UL, 4593380528125082431UL, 16408922859458223821UL],
            Enumerable.Range(0, 5).Select(_ => random.Next()));
    }

    [Fact]
    public void The_same_seed_and_day_always_start_with_the_same_transactions() => Assert.Equal(
    [
        "2025-06-01 Card -7.20 BEAN ORDINARY",
        "2025-06-02 First -5.06 THIRD CRUMPET",
        "2025-06-02 Second -34.95 IRON LARK GYM",
        "2025-06-02 Second -87.96 NORTHERLY OUTFITTERS",
        "2025-06-02 Card -80.50 MILEPOST PETROL",
        "2025-06-02 Card -40.00 CITYHOP TRAVEL CARD TOP UP",
        "2025-06-03 Joint 2239.81 BRAY AND LOWE RENT 4/18 CARROW",
        "2025-06-03 Second -10.44 NOODLE FERRY",
        "2025-06-03 Card -43.77 PIZZA PARLIAMENT",
        "2025-06-04 First -5.68 BEAN ORDINARY",
        "2025-06-04 First -14.39 NOODLE FERRY",
        "2025-06-04 Second -5.68 BEAN ORDINARY",
        "2025-06-04 Second -12.39 THE TIN KETTLE",
        "2025-06-04 Card -130.96 PADDOCK FRESH MARLOW",
        "2025-06-04 Card -55.49 SAFFRON SHED",
        "2025-06-05 Joint 2300.00 TRANSFER FROM 1178",
        "2025-06-05 First 3380.20 HALCYON SYSTEMS PAYROLL",
        "2025-06-05 First -2300.00 TRANSFER TO JOINT 4821",
        "2025-06-05 First -4.87 BEAN ORDINARY",
        "2025-06-05 Second -6.37 THIRD CRUMPET",
    ],
    Report.InOrder(Build(Christmas)).Take(20).Select(Report.Line));

    [Fact]
    public void Building_twice_gives_every_transaction_again_and_another_seed_does_not()
    {
        var first = Report.InOrder(Build(Christmas)).Select(Report.Line).ToList();

        Assert.Equal(first, Report.InOrder(Build(Christmas)).Select(Report.Line));
        Assert.NotEqual(first, Report.InOrder(Build(Christmas, Seed + 1)).Select(Report.Line));
    }

    public static TheoryData<int> Years => [2026, 2027, 2028, 2029];

    /// <summary>Every check on days all over the calendar: each day of the month comes up, in every season.</summary>
    [Theory]
    [MemberData(nameof(Years))]
    public void The_figures_hold_together_whatever_day_it_is(int year)
    {
        var days = Enumerable.Range(0, 34).Select(i => new DateOnly(year, 1, 1).AddDays(i * 11 - (year - 2026) * 3)).ToList();

        Assert.All(days, day => Assert.Empty(HouseholdChecks.Problems(Build(day))));
    }

    [Theory]
    [InlineData("2026-12-25")]
    [InlineData("2026-12-26")]
    [InlineData("2026-12-31")]
    [InlineData("2027-01-01")]
    [InlineData("2027-02-28")]
    [InlineData("2028-02-29")]
    [InlineData("2028-03-01")]
    [InlineData("2028-08-31")]
    [InlineData("2027-07-01")]
    public void Month_ends_and_leap_days_work_and_nothing_is_in_the_future(string date)
    {
        var today = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        var household = Build(today);

        Assert.Empty(HouseholdChecks.Problems(household));
        Assert.Equal(new DateOnly(today.Year, today.Month, 1).AddMonths(-18), household.Start);
        Assert.All(household.Entries, e => Assert.InRange(e.Date, household.Start, today));
        Assert.All(household.Accounts.SelectMany(a => a.Values.Keys.Concat(a.Statements.Keys)), d => Assert.InRange(d, household.Start, today));
        Assert.Contains(household.Loaded, e => e.Date >= today.AddDays(-3));
        // Values left to go stale are, whatever the day.
        foreach (var key in new[] { AccountKey.Home, AccountKey.Unit, AccountKey.SecondSuper, AccountKey.Funds })
        {
            Assert.True(household[key].Values.Keys.Last() < today.AddDays(-90), $"{key} isn't stale.");
        }
    }

    [Fact]
    public void The_untidy_parts_are_there()
    {
        var household = Build(Christmas);

        Assert.InRange(household.Loaded.Count(e => e.Category is null && !e.IsTransfer), 20, 50);
        Assert.All(household.Loaded.Where(e => e.Category is null && !e.IsTransfer), e => Assert.True(e.Date > Christmas.AddDays(-42)));
        var unlinked = household.Loaded.Where(e => e.LeaveUnlinked && e.Cents < 0).ToList();
        Assert.Contains(unlinked, e => e.OtherHalf!.Account == AccountKey.Card);
        Assert.Contains(unlinked, e => e.Account == AccountKey.First);
        Assert.Equal(2, unlinked.Count(e => e.Cents == -200_00));
        var wrong = household.WrongStatement;
        Assert.Equal(household[wrong.Account].BalanceOn(wrong.Date) + 20_00, household[wrong.Account].Statements[wrong.Date]);
        Assert.Equal(0, household[AccountKey.OldSaver].BalanceOn(household[AccountKey.OldSaver].ClosedOn!.Value));
    }

    [Fact]
    public void A_broken_household_is_noticed()
    {
        var household = Build(Christmas);
        var interest = household[AccountKey.HomeLoan].Entries.First(e => e.Description == "INTEREST CHARGED");
        household[AccountKey.HomeLoan].Entries.Remove(interest);
        household[AccountKey.HomeLoan].Entries.Add(new Entry(AccountKey.HomeLoan, interest.Date, interest.Cents - 1, interest.Description, interest.Category));

        household[AccountKey.Joint].Entries.Add(new Entry(AccountKey.Joint, Christmas, -50_000_00, "TOO MUCH"));

        var problems = HouseholdChecks.Problems(household);
        Assert.Contains(problems, p => p.StartsWith("Home loan's interest", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("Joint falls", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(512_400_00, 609, 324, 3_226_16)]
    [InlineData(24_600_00, 749, 48, 594_69)]
    public void Minimum_repayments_are_the_designs(long owed, int rate, int months, long expected) =>
        Assert.Equal(expected, InterestMeter.MinimumRepayment(owed, rate, months));

    [Fact]
    public void Interest_rounds_half_a_cent_up_and_starts_again()
    {
        var meter = new InterestMeter();
        meter.AccrueDay(InterestMeter.UnitsPerCent / 2, 1);
        Assert.Equal(1, meter.Charge());
        Assert.Equal(0, meter.Charge());
        // An offset larger than the loan earns nothing.
        meter.AccrueDay(-100_000_00, 600);
        Assert.Equal(0, meter.Charge());
    }
}
