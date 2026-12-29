using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>Months that are dearer or cheaper than the rest, where every full year says the same.</summary>
public class SeasonTests
{
    /// <summary>Monday 4 January, so a December is in the recent weeks.</summary>
    private static readonly DateOnly Today = new(2027, 1, 4);
    private static readonly Weeks Recent = new(Today.AddDays(-91), Today.AddDays(-1));
    private static readonly Guid Everyday = new("11111111-1111-1111-1111-111111111111"), Card = new("22222222-2222-2222-2222-222222222222");
    private int ids;

    private Payment Paid(DateOnly on, long cents, string text = "Any Shop", Guid? account = null) => new(new(++ids, 0, 0, new byte[8]), account ?? Everyday, on, cents, text);

    /// <summary>One payment on each day of some years, by the day.</summary>
    private List<Payment> Daily(int years, Func<DateOnly, long> cents) =>
        [.. Enumerable.Range(1, Today.DayNumber - Today.AddYears(-years).DayNumber).Select(i => Today.AddDays(-i)).Select(on => Paid(on, -cents(on))).Where(p => p.Cents != 0)];

    private static PaymentFlow Out(IReadOnlyList<Payment> payments, int years = 2, IReadOnlyDictionary<Guid, DateOnly>? began = null) => new("any", true, payments, Recent, Today.AddYears(-years), Began: began);

    private static FlowSignal Find(PaymentFlow flow, bool isOn = true, Dictionary<Guid, PaymentSaid>? answers = null, DateOnly? readFrom = null) =>
        SignalFinder.Find([flow], [.. flow.Payments.Where(p => -p.Cents >= RecentPayments.LeastAlikeCents)], isOn: isOn, answers: answers, readFrom: readFrom).Flows[0];

    private static long December(DateOnly on) => on.Month == 12 ? 20_00 : 10_00;

    /// <summary>
    /// $10 a day and $20 in December: 52 weeks come to $3,950, and December to $620 of it. Without this they would be $4,880, for the December in the recent weeks. The other months are a little under
    /// the year's mean, which is too little to stand out, so it isn't to the cent.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void A_dear_month_is_told_from_the_level(int years)
    {
        var found = Find(Out(Daily(years, December), years));

        Assert.Equal(years, found.Season!.Years);
        Assert.InRange(-found.For(52), 3_900_00, 4_100_00);
        Assert.InRange(-found.In(new(new(2027, 12, 1), new(2027, 12, 31))), 580_00, 625_00);
        Assert.InRange(-found.In(new(new(2027, 6, 1), new(2027, 6, 30))), 298_00, 315_00);
        // All of a year's days have all of it, but for the 365th.
        Assert.InRange(found.In(new(new(2027, 1, 1), new(2027, 12, 30))) - found.For(52), -20_00, 20_00);
    }

    [Fact]
    public void One_year_or_months_that_differ_between_the_years_say_nothing()
    {
        Assert.Null(Find(Out(Daily(1, December), 1)).Season);
        // A dear December and then a dear June.
        Assert.Null(Find(Out(Daily(2, on => (on.Year, on.Month) is (2025, 12) or (2026, 6) ? 20_00 : 10_00))).Season);
        // Dear in two of three.
        Assert.Null(Find(Out(Daily(3, on => on.Month == 12 && on.Year != 2025 ? 20_00 : 10_00), 3)).Season);
        Assert.Null(Find(Out(Daily(2, _ => 10_00))).Season);
        // A fifth more is no more than chance makes.
        Assert.Null(Find(Out(Daily(2, on => on.Month == 12 ? 12_00 : 10_00))).Season);
    }

    [Fact]
    public void It_goes_by_the_least_that_any_year_shows()
    {
        var found = Find(Out(Daily(2, on => on.Month != 12 ? 10_00 : on.Year == 2025 ? 30_00 : 20_00)));

        Assert.InRange(found.Season!.Months[11] / (double)found.Season.Months[5], 1.7, 2.01);
    }

    /// <summary>A bill of $1,900 each March isn't in the last weeks at all, and those before Christmas would say that nothing is ever paid.</summary>
    [Fact]
    public void A_yearly_bill_that_is_not_in_the_recent_weeks_comes_in_its_month()
    {
        var bills = new[] { 2025, 2026 }.Select(y => Paid(new(y, 3, 9), -1_900_00, "Any Insurer")).ToList();
        // One like nothing else, last year only: it is in no month to come.
        var roof = Paid(new(2026, 8, 5), -5_000_00, "Any Roofer");

        var found = Find(Out(bills));
        // 364 of a year's 365 days.
        Assert.Equal(-1_894_79, found.For(52));
        Assert.InRange(-found.In(new(new(2027, 3, 1), new(2027, 3, 31))), 1_880_00, 1_920_00);
        Assert.Equal(0, found.In(new(new(2027, 5, 1), new(2027, 5, 31))));
        Assert.True(-Find(Out([.. bills, roof])).For(52) <= 1_900_00);
    }

    /// <summary>What a day costs.</summary>
    private static long Course(string name, DateOnly on) => name switch
    {
        "yearly" => on is { Month: 3, Day: 28 } ? 1_900_00 : 0,
        "yearly beside food" => 20_00 + (on is { Month: 3, Day: 28 } ? 1_900_00 : 0),
        "half-yearly" => 20_00 + (on is { Month: 3 or 9, Day: 28 } ? 950_00 : 0),
        "quarterly" => 20_00 + (on is { Month: 2 or 5 or 8 or 11, Day: 20 } ? 475_00 : 0),
        "December twice as dear" => December(on),
        "winter power" => on.Day != 18 ? 0 : on.Month is >= 6 and <= 9 ? 460_00 : 190_00,
        "fortnightly" => on.DayNumber % 14 == 3 ? 500_00 : 0,
        "40% more from each December" => on.AddMonths(1).Year switch { <= 2025 => 10_00, 2026 => 14_00, 2027 => 19_60, _ => 27_44 },
        _ => 20_00,
    };

    /// <summary>
    /// Asked on each Monday of a year what 52 weeks come to, before a bill is paid, on its day, while it is in the recent weeks and after. A yearly $1,900 on 28 March used to be spread twice, and was
    /// nothing in the days before it. It is never further off than without the time of year by more than a fiftieth, and with something to know it is no further off than that at all.
    /// </summary>
    [Theory]
    [InlineData("yearly", true)]
    [InlineData("yearly beside food", true)]
    [InlineData("half-yearly", true)]
    [InlineData("quarterly", true)]
    [InlineData("December twice as dear", true)]
    [InlineData("winter power", true)]
    [InlineData("none", false)]
    [InlineData("fortnightly", false)]
    [InlineData("40% more from each December", false)]
    public void On_no_Monday_of_a_year_is_it_worse(string name, bool hasSeason)
    {
        for (var today = Today; today.Year == 2027; today = today.AddDays(7))
        {
            var paid = Enumerable.Range(1, today.DayNumber - today.AddYears(-2).DayNumber).Select(i => today.AddDays(-i)).Where(on => Course(name, on) > 0).Select(on => Paid(on, -Course(name, on), Course(name, on) > 100_00 ? "Any Company" : "Any Shop")).ToList();
            var flow = new PaymentFlow("any", true, paid, new(today.AddDays(-91), today.AddDays(-1)), today.AddYears(-2));
            // A whole year, so that a day of March isn't in it twice or never.
            var fact = Enumerable.Range(0, today.AddYears(1).DayNumber - today.DayNumber).Sum(i => Course(name, today.AddDays(i))) * 364 / 365;
            var with = SignalFinder.Find([flow], [.. paid.Where(p => -p.Cents >= RecentPayments.LeastAlikeCents)]).Flows[0];
            var (off, without) = (Math.Abs(-with.For(52) - fact), Math.Abs(-(with with { Season = null }).For(52) - fact));

            Assert.True(off <= without + (fact / 50), $"{name} on {today}: {-with.For(52)} and not {fact}");
            if (hasSeason) Assert.True(off <= fact / 50, $"{name} on {today}: {-with.For(52)} and not {fact}");
            else Assert.Null(with.Season);
        }
    }

    /// <summary>
    /// $300 a week of childcare until the end of September, or lessons that began in October, and a school fee of $3,000 each 5 February. What is said is the fee and what goes on. The last twelve months
    /// said $13,463 when the childcare had ended.
    /// </summary>
    [Theory]
    [InlineData("ended", 300, 3_000)]
    [InlineData("began", 150, 10_800)]
    [InlineData("began", 60, 6_120)]
    [InlineData("goes on", 60, 6_120)]
    public void What_ended_or_began_within_the_year_is_known_beside_a_yearly_fee(string how, int weekly, int year)
    {
        var turn = new DateOnly(2026, 10, 1);
        foreach (var today in new[] { Today, Today.AddDays(14), Today.AddDays(70), Today.AddDays(140), Today.AddDays(196) })
        {
            var paid = Enumerable.Range(1, today.DayNumber - today.AddYears(-2).DayNumber).Select(i => today.AddDays(-i)).SelectMany(on => new[]
            {
                on.DayOfWeek == DayOfWeek.Monday && (how == "goes on" || on < turn == (how == "ended")) ? Paid(on, -weekly * 100, "Any Care") : null,
                on is { Month: 2, Day: 5 } ? Paid(on, -3_000_00, "Any School") : null,
            }).OfType<Payment>().ToList();
            var flow = new PaymentFlow("any", true, paid, new(today.AddDays(-91), today.AddDays(-1)), today.AddYears(-2));

            var found = Find(flow);

            // Once most of the last year is without the childcare, the two years are too unlike to say what a month is like, and it goes by the recent weeks as without any of this.
            if (how == "ended" && today > Today.AddDays(28))
            {
                Assert.Null(found.Season);
                continue;
            }

            // The first months of a new level can have a Monday more or less than their part, so it is within a tenth.
            Assert.InRange(-found.For(52), year * 90L, year * 110L);
            // The fee is in its month, and the rest in all of them.
            var month = 3_000 + (how == "ended" ? 0 : weekly * 29 / 7);
            Assert.InRange(-found.In(new(new(2028, 2, 1), new(2028, 2, 29))), month * 88L, month * 112L);
        }
    }

    /// <summary>When an account's file is old, the days since aren't days of nothing. A large payment in the last month alone isn't a new level either.</summary>
    [Fact]
    public void An_old_file_and_one_large_payment_are_no_turn()
    {
        var gone = Daily(2, on => (on < Today.AddDays(-60) ? 20_00 : 0) + (on is { Month: 3, Day: 28 } ? 1_900_00 : 0));

        Assert.True(Find(Out(gone)).Season!.HasTurned);
        Assert.False(Find(Out(gone) with { Ended = new Dictionary<Guid, DateOnly> { [Everyday] = Today.AddDays(-61) } }).Season!.HasTurned);
        Assert.True(Find(Out(gone) with { Ended = new Dictionary<Guid, DateOnly> { [Card] = Today.AddDays(-61) } }).Season!.HasTurned);
        // Like one two years before, so it isn't left out.
        var again = Daily(2, on => 20_00 + (on is { Month: 3, Day: 28 } ? 1_900_00 : 0) + (on == Today.AddDays(-9) || on == Today.AddDays(-300) ? 900_00 : 0));
        Assert.False(Find(Out(again)).Season!.HasTurned);
    }

    /// <summary>What is cheap or dear at this time of each year hasn't ended or begun.</summary>
    [Fact]
    public void The_time_of_year_is_no_turn()
    {
        Assert.All(Enumerable.Range(0, 12), month =>
        {
            var found = Find(Out(Daily(2, on => (on.Month + month) % 12 < 3 ? 10_00 : 20_00)));
            Assert.False(found.Season?.HasTurned == true);
        });
    }

    /// <summary>The card's records begin nine months ago. What it paid before isn't here, and would make the early months cheap.</summary>
    [Fact]
    public void An_account_that_opened_later_is_not_months_of_nothing()
    {
        var opened = new DateOnly(2026, 4, 1);
        var payments = Daily(2, December).Select(p => p.On >= opened ? p with { Account = Card } : p).ToList();
        Dictionary<Guid, DateOnly> Began(DateOnly card) => new() { [Everyday] = Today.AddYears(-2), [Card] = card };

        Assert.NotNull(Find(Out(payments, began: Began(Today.AddYears(-2)))).Season);
        Assert.Null(Find(Out(payments, began: Began(opened))).Season);
        // A coffee on another card changes nothing.
        Assert.NotNull(Find(Out([.. Daily(2, December), Paid(Today.AddDays(-9), -5_00, account: Card)], began: Began(opened))).Season);
        // Neither is what wasn't read.
        Assert.Null(Find(Out(Daily(2, December)), readFrom: Today.AddYears(-2).AddDays(1)).Season);
    }

    /// <summary>It is a choice by itself, and what is unusual another.</summary>
    [Fact]
    public void It_is_turned_off_by_itself()
    {
        var flow = Out(Daily(2, December));

        var off = SignalFinder.Find([flow], [], hasSeasons: false).Flows[0];

        Assert.Null(off.Season);
        Assert.Equal(off.Goes.Cents, off.For(13));
        Assert.NotNull(Find(flow, isOn: false).Season);
    }

    /// <summary>What the details say of it: each December there was, and the middle one of the last twelve months.</summary>
    [Fact]
    public void It_knows_what_its_dearest_month_came_to()
    {
        var season = Find(Out(Daily(2, December))).Season!;

        // 31 days at 20 dollars; and 31 at 10.
        Assert.Equal([new(2025, 12, 620_00), new(2026, 12, 620_00)], season.Past);
        Assert.Equal(310_00, season.UsualCents);
    }

    /// <summary>$900 each December for a present that was said to be a one-off both times: December is like any other month. Said to come again, it is in.</summary>
    [Fact]
    public void An_answer_goes_first()
    {
        var gifts = new[] { 2025, 2026 }.Select(y => Paid(new(y, 12, 18), -900_00, $"Any Jeweller {y}")).ToList();
        var flow = Out([.. Daily(2, _ => 10_00), .. gifts]);

        Assert.NotNull(Find(flow).Season);
        var found = Find(flow, answers: gifts.ToDictionary(g => g.Id, _ => PaymentSaid.OneOff));
        Assert.Null(found.Season);
        Assert.Equal(-910_00, found.For(13));
        Assert.NotNull(Find(flow, answers: gifts.ToDictionary(g => g.Id, _ => PaymentSaid.Again)).Season);
    }

    /// <summary>$1,900 each 28 March, said in April to happen again: a year has it once, $36.54 a week. A thirteenth of it, $146.16, is what the recent weeks alone would have said.</summary>
    [Fact]
    public void A_yearly_bill_that_will_happen_again_is_told_as_what_a_week_of_the_year_has_of_it()
    {
        var today = new DateOnly(2027, 4, 5);
        var bills = new[] { 2025, 2026, 2027 }.Select(y => Paid(new(y, 3, 28), -1_900_00, "Any Insurer")).ToList();
        var answers = new Dictionary<Guid, PaymentAnswerEntity> { [bills[2].Id] = new() { TransactionId = bills[2].Id, Answer = PaymentSaid.Again } };
        var found = SignalFinder.Find([new("any", true, bills, new(today.AddDays(-91), today.AddDays(-1)), new(2025, 1, 6))], bills, answers: answers.ToDictionary(a => a.Key, a => a.Value.Answer)).Flows[0];

        Assert.True(found.Season!.IsByLastYear(found.Goes, 13));
        Assert.Equal(36_54, Assert.Single(PlanBuilder.AnsweredIn([(found, null)], answers)).WeeklyCents);
    }

    [Fact]
    public void Money_in_and_transfers_have_none()
    {
        var paid = Daily(2, December).ConvertAll(p => p with { Cents = -p.Cents });

        Assert.Null(Find(Out(paid) with { MoneyOut = false }).Season);
        Assert.Null(Find(Out(paid) with { MoneyOut = false, IsTransfer = true }).Season);
    }

    /// <summary>Of the households it was measured with (the design, section 4), a few: nearer where there is a season, and as good as the same where there is none.</summary>
    [Fact]
    public void It_is_nearer_with_a_season_and_does_nothing_without()
    {
        Assert.True(Worst("winter power", true) < Worst("winter power", false) * 0.9);
        Assert.True(Worst("a yearly and a quarterly bill", true) < Worst("a yearly and a quarterly bill", false) * 0.6);
        Assert.True(Worst("noisy", true) < Worst("noisy", false) * 1.15);

        // How far off the worst month of the next year is.
        static double Worst(string kind, bool hasSeason) => Enumerable.Range(3_000, 30).Average(seed =>
        {
            var house = new YearsAhead(kind, 106, seed);
            var flows = SignalFinder.Find(house.Flows, house.Records).Flows.Where(f => f.Flow.MoneyOut).Select(f => hasSeason ? f : f with { Season = null }).ToList();
            return Enumerable.Range(0, 12).Max(month =>
            {
                var (from, until) = (house.Today.AddMonths(month), house.Today.AddMonths(month + 1));
                var days = Enumerable.Range(0, until.DayNumber - from.DayNumber).Select(from.AddDays).ToList();
                return Math.Abs(days.Sum(house.Expected) + flows.Sum(f => f.Season is null ? f.For(52) * days.Count / 364.0 : f.In(new(from, until.AddDays(-1)))));
            });
        });
    }

    /// <summary>Three years of records, so that years are gone through for each past day too.</summary>
    [Fact]
    public void Years_of_a_large_household_are_quick()
    {
        var (quarter, whole) = (Household(10), Household(40));

        Growth.StaysEven(() => SignalFinder.Find(quarter, []), () => SignalFinder.Find(whole, []));

        List<PaymentFlow> Household(int count)
        {
            var random = new Random(1);
            return [.. Enumerable.Range(0, count).Select(f => Out([.. Enumerable.Range(0, 900).Select(_ => Today.AddDays(-1 - random.Next(1_095))).Select(on => Paid(on, -random.Next(5_00, 150_00) * (on.Month == 12 ? 3 : 1)))], 3) with { Name = $"{f}", Group = "all" })];
        }
    }
}
