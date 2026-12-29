using Foyer.Tests;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Recurring;
using Prospera.Server.Web;
using static Prospera.UnitTests.Recurring.BillTellingsTests;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests.Recurring;

/// <summary>When someone is told of a bill, and in which words. Invented bills.</summary>
public class BillTellingsTests
{
    internal static readonly DateOnly Due = new(2027, 1, 14);
    private static readonly Guid Alex = Guid.NewGuid(), Sam = Guid.NewGuid();
    private static readonly TellingChoices Usually = Choices(new());

    private static TellingChoices Choices(Chosen chosen) => TellingChoices.Of(chosen, "alex");

    internal static ComingBill Bill(long cents = 1240_00, Frequency frequency = Frequency.Yearly, bool varies = false, long? last = null, bool likely = false, short? remind = null, string name = "Car insurance", LastPayment? perhaps = null, params Guid[] owners) =>
        new(Guid.NewGuid(), Due, name, cents, varies, frequency, last is { } paid ? new(Guid.NewGuid(), new(2026, 1, 12), -paid) : null, likely, remind, null, owners, perhaps);

    private static BillTelling? Before(int days, ComingBill bill, TellingChoices? choices = null) => BillTellings.On(Due.AddDays(-days), bill, choices ?? Usually);

    [Fact]
    public void A_big_bill_is_told_of_three_weeks_ahead_and_again_three_days_ahead()
    {
        Assert.Equal([null, BillTelling.Early, BillTelling.Early, BillTelling.Last, BillTelling.Last, null], new[] { 22, 21, 4, 3, 0, -1 }.Select(d => Before(d, Bill())));
        Assert.Equal(BillTelling.Early, Before(21, Bill(500_00)));
    }

    [Fact]
    public void A_middling_one_once_and_a_small_one_never()
    {
        Assert.Equal([null, null, BillTelling.Last], new[] { 21, 4, 3 }.Select(d => Before(d, Bill(499_99))));
        Assert.Equal(BillTelling.Last, Before(3, Bill(100_00)));
        Assert.Null(Before(0, Bill(99_99)));
    }

    [Fact]
    public void One_that_varies_goes_by_what_it_was_last_time()
    {
        Assert.Equal(BillTelling.Early, Before(21, Bill(200_00, varies: true, last: 612_00)));
        // A low last one, after a rebate say, hides no big bill: the larger of the two is its size.
        Assert.Equal(BillTelling.Last, Before(3, Bill(200_00, varies: true, last: 60_00)));
        Assert.Equal(BillTelling.Early, Before(21, Bill(600_00, varies: true, last: 60_00)));
        Assert.Null(Before(21, Bill(200_00, last: 612_00)));
    }

    [Theory]
    [InlineData(Frequency.Weekly, false, false)]
    [InlineData(Frequency.Fortnightly, false, false)]
    [InlineData(Frequency.FourWeekly, false, false)]
    [InlineData(Frequency.Monthly, false, false)]
    [InlineData(Frequency.Quarterly, true, true)]
    [InlineData(Frequency.HalfYearly, true, true)]
    [InlineData(Frequency.Yearly, true, true)]
    public void One_that_comes_often_is_never_always_being_told_of(Frequency frequency, bool atTwoWeeks, bool atThree)
    {
        Assert.Equal((atTwoWeeks, atThree), (Before(14, Bill(frequency: frequency)) is not null, Before(21, Bill(frequency: frequency)) is not null));
        Assert.Equal(frequency >= Frequency.Monthly, Before(0, Bill(frequency: frequency)) is not null);
    }

    [Fact]
    public void A_big_one_every_month_is_told_of_once_unless_the_bill_says_more()
    {
        var rent = Bill(2000_00, Frequency.Monthly);
        Assert.Equal([null, null, BillTelling.Last, BillTelling.Last], new[] { 14, 4, 3, 0 }.Select(d => Before(d, rent)));
        Assert.Equal([null, BillTelling.Once], new[] { 15, 14 }.Select(d => Before(d, rent with { RemindDays = 14 })));
    }

    [Fact]
    public void One_with_a_payment_that_may_be_its_own_is_asked_about_and_said_to_be_due_shortly_before()
    {
        var paid = new LastPayment(Guid.NewGuid(), new(2026, 12, 27), -1240_00);
        Assert.Equal([null, BillTelling.Asked, BillTelling.Asked, BillTelling.AskedLast, BillTelling.AskedLast, null], new[] { 22, 18, 4, 3, 0, -1 }.Select(d => Before(d, Bill(perhaps: paid))));
        // One that is only told of shortly before is never asked about, and one told of once well ahead has its last word shortly before too.
        Assert.Equal([null, BillTelling.Asked, BillTelling.Asked, BillTelling.AskedLast], new[] { 22, 21, 4, 3 }.Select(d => Before(d, Bill(200_00, perhaps: paid, remind: 21))));
        Assert.Equal([null, BillTelling.AskedLast], new[] { 2, 1 }.Select(d => Before(d, Bill(200_00, perhaps: paid, remind: 1))));
        Assert.Equal([null, BillTelling.AskedLast], new[] { 4, 3 }.Select(d => Before(d, Bill(perhaps: paid), Choices(new Chosen().With(ProsperaSettings.BillsBigDays, 1)))));
        Assert.Equal([null, BillTelling.AskedLast], new[] { 4, 3 }.Select(d => Before(d, Bill(200_00, perhaps: paid))));
        // Nor is it asked of one they wouldn't have been told of.
        Assert.Null(Before(3, Bill(perhaps: paid, remind: -1)));
    }

    [Fact]
    public void A_date_has_one_last_word_and_what_was_said_before_it_gives_way()
    {
        var (due, perhaps) = (Bill(), Bill(perhaps: new(Guid.NewGuid(), new(2026, 12, 27), -1240_00)));
        Assert.Equal([BillTelling.Early, BillTelling.Once, BillTelling.Last, BillTelling.AskedLast], Enum.GetValues<BillTelling>().Where(t => BillTellings.Holds(t, due)));
        Assert.Equal([BillTelling.Asked, BillTelling.Last, BillTelling.AskedLast], Enum.GetValues<BillTelling>().Where(t => BillTellings.Holds(t, perhaps)));

        foreach (var word in new[] { BillTelling.Last, BillTelling.AskedLast }) Assert.All(Enum.GetValues<BillTelling>(), t => Assert.True(BillTellings.Covers(word, t)));
        Assert.False(BillTellings.Covers(BillTelling.Early, BillTelling.Last));
        Assert.False(BillTellings.Covers(BillTelling.Asked, BillTelling.AskedLast));
        // Told of once is once.
        Assert.True(BillTellings.Covers(BillTelling.Once, BillTelling.Last));
    }

    [Fact]
    public void Of_a_bill_that_comes_often_only_the_next_date_is_told_of()
    {
        var first = Bill(90_00, Frequency.Weekly, remind: 28);
        ComingBill[] cleaner = [first with { Due = Due.AddDays(14) }, first, first with { Due = Due.AddDays(7) }];

        Assert.Equal([Due], BillTellings.ToTell(cleaner, Alex, Usually, _ => Due.AddDays(-5)).Select(t => t.Bill.Due));
        // A day later that one is past, and the next takes its place.
        Assert.Equal([Due.AddDays(7)], BillTellings.ToTell(cleaner, Alex, Usually, _ => Due.AddDays(1)).Select(t => t.Bill.Due));
    }

    [Fact]
    public void What_was_said_of_the_bill_itself_goes_first()
    {
        Assert.Null(Before(0, Bill(remind: -1)));
        Assert.Equal([null, BillTelling.Once, BillTelling.Last], new[] { 8, 7, 3 }.Select(d => Before(d, Bill(1_00, Frequency.Weekly, remind: 7))));
        Assert.Equal([null, BillTelling.Last], new[] { 1, 0 }.Select(d => Before(d, Bill(remind: 0))));
    }

    [Fact, Setting("prospera.bills_from")]
    public void Small_is_what_they_chose()
    {
        Assert.Null(Before(3, Bill(100_00), Choices(new Chosen().With(ProsperaSettings.BillsFrom, 101))));
        Assert.Equal(BillTelling.Last, Before(3, Bill(1), Choices(new Chosen().With(ProsperaSettings.BillsFrom, 0))));
    }

    [Fact, Setting("prospera.bills_days")]
    public void Shortly_before_is_what_they_chose() => Assert.Equal([null, BillTelling.Last], new[] { 11, 10 }.Select(d => Before(d, Bill(200_00), Choices(new Chosen().With(ProsperaSettings.BillsDays, 10)))));

    [Fact, Setting("prospera.bills_big_from")]
    public void Big_is_what_they_chose() => Assert.Null(Before(21, Bill(1240_00), Choices(new Chosen().With(ProsperaSettings.BillsBigFrom, 2000))));

    [Fact, Setting("prospera.bills_big_days")]
    public void Well_ahead_is_what_they_chose()
    {
        Assert.Equal([null, BillTelling.Early], new[] { 29, 28 }.Select(d => Before(d, Bill(), Choices(new Chosen().With(ProsperaSettings.BillsBigDays, 28)))));
        // Sooner than shortly before is the once.
        Assert.Equal([null, BillTelling.Last], new[] { 4, 3 }.Select(d => Before(d, Bill(), Choices(new Chosen().With(ProsperaSettings.BillsBigDays, 1)))));
    }

    [Fact, Setting("prospera.bills_whose")]
    public void The_other_persons_own_only_when_they_chose_everyones()
    {
        Assert.True(Bill(owners: [Alex]).IsTheirs(Alex, Usually));
        Assert.True(Bill(owners: [Sam, Alex]).IsTheirs(Alex, Usually));
        Assert.False(Bill(owners: [Sam]).IsTheirs(Alex, Usually));
        // Joint between others isn't everyone's; an account that is nobody's is.
        Assert.False(Bill(owners: [Sam, Guid.NewGuid()]).IsTheirs(Alex, Usually));
        Assert.True(Bill().IsTheirs(Alex, Usually));
        Assert.True(Bill(owners: [Sam]).IsTheirs(Alex, Choices(new Chosen().With(ProsperaSettings.BillsWhose, ProsperaSettings.Everyones))));
    }
}

public class BillWordsTests
{
    private static (string, string) Told(ComingBill bill, int before = 5) => BillWords.One(bill, Due.AddDays(-before));

    [Fact]
    public void A_yearly_one_says_what_it_was_last_time() =>
        Assert.Equal(("Car insurance is due around 14 January", "It was $1,240.00 last time, on 12 January 2026."), Told(Bill(last: 1240_00)));

    [Fact]
    public void A_fixed_amount_that_is_another_now_is_said_first() =>
        Assert.Equal("$1,300.00. It was $1,240.00 last time, on 12 January 2026.", Told(Bill(1300_00, last: 1240_00)).Item2);

    [Fact]
    public void One_that_varies_never_says_what_is_due() =>
        Assert.Equal("It was $612.00 last time, on 12 January 2026.", Told(Bill(580_00, Frequency.Quarterly, varies: true, last: 612_00)).Item2);

    [Fact]
    public void Without_a_last_time_it_says_what_it_is_down_for()
    {
        Assert.Equal(("Internet is due on 14 January", "$95.00."), Told(Bill(95_00, Frequency.Monthly, name: "Internet")));
        Assert.Equal("About $95.00.", Told(Bill(95_00, varies: true)).Item2);
        Assert.Equal(["Internet is due today", "Internet is due tomorrow"], new[] { 0, 1 }.Select(d => Told(Bill(95_00, Frequency.Monthly, name: "Internet"), d).Item1));
    }

    [Fact]
    public void One_nobody_added_is_likely() => Assert.Equal(
        ("Car Rego is likely due around 14 January", "It was $900.00 last time, on 12 January 2026. Prospera found it in your transactions. Open it to add it, or say it isn't a bill."),
        Told(Bill(900_00, last: 900_00, likely: true, name: BillWords.NameOf("CAR REGO"))));

    [Fact]
    public void Several_are_one_with_the_first_three_named()
    {
        var bills = new[] { Bill(last: 1240_00), Bill(900_00, last: 880_00, likely: true, name: "Car Rego"), Bill(95_00, Frequency.Monthly, name: "Internet"), Bill(name: "Rates"), Bill(name: "Water") };

        Assert.Equal(("5 bills are coming up", "Car insurance around 14 January, $1,240.00; Car Rego (likely) around 14 January, $880.00 last time; Internet on 14 January, $95.00; and 2 more."),
            BillWords.Several(bills, _ => Due.AddDays(-5)));
    }

    [Fact]
    public void Each_of_several_goes_by_the_day_where_it_is()
    {
        var bills = new[] { Bill(95_00, Frequency.Monthly, name: "Internet"), Bill(95_00, Frequency.Monthly, name: "Phone") with { TimeZone = "Pacific/Auckland" } };

        Assert.Equal("Internet tomorrow, $95.00; Phone today, $95.00.", BillWords.Several(bills, b => b.TimeZone is null ? Due.AddDays(-1) : Due).Body);
    }

    [Fact]
    public void A_payment_that_may_be_it_is_asked_about()
    {
        var paid = Bill(last: 1180_00, perhaps: new(Guid.NewGuid(), new(2026, 12, 27), -1240_00));

        Assert.Equal(("Car insurance: was this it, on 27 December?", "$1,240.00 was paid then. Open it to mark the one due around 14 January as paid."), Told(paid));
        // Shortly before, it's due unless that was it.
        var left = paid with { Unless = true };
        Assert.Equal(("Car insurance is due around 14 January", "Unless the payment on 27 December was for it."), Told(left));
        Assert.Equal("2 bills are coming up", BillWords.Several([left, left], _ => Due.AddDays(-3)).Title);
        Assert.Equal(("2 bills are coming up", "Car insurance around 14 January, may be paid already; Rates around 14 January, $1,240.00."), BillWords.Several([paid, Bill(name: "Rates")], _ => Due.AddDays(-5)));
        Assert.Equal("2 bills may be paid already", BillWords.Several([paid, paid], _ => Due.AddDays(-5)).Title);
    }
}

public class BillsAheadTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static Google.Type.Date Day(int year, int month, int day) => new() { Year = year, Month = month, Day = day };

    private static Occurrence On(string item, Google.Type.Date day, long cents, OccurrenceState state = OccurrenceState.Due, RecurringKind kind = RecurringKind.Bill) =>
        new() { ItemId = item, Name = item, Kind = kind, Due = day, PlannedCents = cents, State = state };

    private static RecurringItem Item(string id, Contracts.V1.Frequency frequency) => new() { Id = id, Name = id, Kind = RecurringKind.Bill, Frequency = frequency };

    [Fact]
    public void Months_count_what_was_added_and_the_list_has_the_seldom_ones_and_the_likely()
    {
        var insurance = Item("Insurance", Contracts.V1.Frequency.Yearly);
        (insurance.LastPaidOn, insurance.LastPaidCents) = (Day(2026, 1, 12), -1240_00);
        var likely = new RecurringSuggestion
        {
            Kind = RecurringKind.Bill, MatchText = "WATER CO", Frequency = Contracts.V1.Frequency.Quarterly, AmountCents = -300_00, NextDue = Day(2027, 2, 3),
            Evidence = { new SuggestionEvidence { TransactionId = "t", Date = Day(2026, 11, 3), AmountCents = -310_00 } },
        };
        var ahead = BillsAhead.Of(Today,
            [
                On("Internet", Day(2026, 12, 24), -95_00, OccurrenceState.Late), On("Internet", Day(2026, 12, 28), -95_00), On("Internet", Day(2027, 1, 28), -95_00), On("Insurance", Day(2027, 1, 14), -1300_00),
                On("Pay", Day(2027, 1, 15), 5000_00, kind: RecurringKind.Income), On("Internet", Day(2027, 2, 28), -95_00, OccurrenceState.Skipped),
            ],
            [Item("Internet", Contracts.V1.Frequency.Monthly), insurance], [likely]);

        Assert.Equal(12, ahead.Months.Count);
        Assert.Equal([(new DateOnly(2026, 12, 1), 95_00L), (new DateOnly(2027, 1, 1), 1395_00L), (new DateOnly(2027, 2, 1), 0L)], ahead.Months.Take(3));
        Assert.Equal([("Insurance", new DateOnly(2027, 1, 14), false), ("Water Co", new DateOnly(2027, 2, 3), true), ("Water Co", new DateOnly(2027, 5, 3), true), ("Water Co", new DateOnly(2027, 8, 3), true), ("Water Co", new DateOnly(2027, 11, 3), true)],
            ahead.Seldom.Select(b => (b.Name, b.Due, b.IsLikely)));
        Assert.Equal((new DateOnly(2026, 1, 12), 1240_00L), ahead.Seldom[0].Last);
        Assert.Equal((new DateOnly(2026, 11, 3), 310_00L), ahead.Seldom[1].Last);
    }
}
