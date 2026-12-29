using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;
using Prospera.Server.Recurring;
using Frequency = Prospera.Forecasting.Frequency;

namespace Prospera.UnitTests.Signals;

/// <summary>Which past payments a recurring item stands for, and what an assistant hears of the rest.</summary>
public class ItemsBeforeTests
{
    private static readonly Guid Everyday = Guid.NewGuid(), Savings = Guid.NewGuid();

    /// <summary>Entered now, and first due in January.</summary>
    private static RecurringItemEntity Item(RecurringKind kind, long cents)
    {
        var (id, from) = (Guid.NewGuid(), new DateOnly(2027, 1, 5));
        return new()
        {
            Id = id, Name = "Any", MatchText = "ANY WORDS", Kind = kind, AccountId = Everyday, OtherAccountId = kind == RecurringKind.Transfer ? Savings : null, Frequency = Frequency.Monthly, FirstDue = from,
            Account = new() { Name = "Everyday", Institution = "" }, OtherAccount = kind == RecurringKind.Transfer ? new() { Name = "Savings", Institution = "" } : null,
            Amounts = [new() { ItemId = id, From = from, AmountCents = cents }],
        };
    }

    private static Candidate Paid(int month, long cents) => new(Guid.NewGuid(), Everyday, new(2026, month, 5), cents, "ANY WORDS 123");

    /// <summary>A transfer out of the account is less than zero, as its payments are. One that is more than zero comes in, and none of these paid it.</summary>
    [Theory]
    [InlineData(RecurringKind.Bill, -2_000_00, -2_000_00, true)]
    [InlineData(RecurringKind.Income, 2_000_00, 2_000_00, true)]
    [InlineData(RecurringKind.Transfer, -2_000_00, -2_000_00, true)]
    [InlineData(RecurringKind.Transfer, 2_000_00, -2_000_00, false)]
    public void An_item_that_only_begins_later_stands_for_its_past_payments(RecurringKind kind, long cents, long paid, bool isTaken)
    {
        List<Candidate> monthly = [.. Enumerable.Range(1, 12).Select(m => Paid(m, paid))];
        var other = Paid(11, paid * 29 / 20) with { Date = new(2026, 11, 18) };

        Assert.Equal(isTaken ? monthly.Select(m => m.Id).Order() : [], PlanBuilder.LikeItems([Item(kind, cents)], [other, .. monthly], Usual.Match).Order());
        Assert.All(monthly, m => Assert.Equal(isTaken, PlanBuilder.Like(Item(kind, cents), m, Usual.Match)));
    }

    /// <summary>Two people's rents on one day and one item: the second is other money, before the recent weeks as in them, or it would seem to have begun with them.</summary>
    [Fact]
    public void Of_two_alike_on_one_day_an_item_stands_for_one()
    {
        List<Candidate> twice = [.. Enumerable.Range(1, 8).SelectMany(m => new[] { Paid(m, -2_000_00), Paid(m, -2_000_00) })];

        Assert.Equal(8, PlanBuilder.LikeItems([Item(RecurringKind.Bill, -2_000_00)], twice, Usual.Match).Count);
        Assert.Equal(16, PlanBuilder.LikeItems([Item(RecurringKind.Bill, -2_000_00), Item(RecurringKind.Bill, -2_000_00)], twice, Usual.Match).Count);
    }

    /// <summary>The item is $2,240 from January. Before a rise of 12% it was $2,000, on other days of the month. Beyond half it is another bill with the same words.</summary>
    [Theory]
    [InlineData(-2_000_00, true)]
    [InlineData(-1_120_00, true)]
    [InlineData(-3_360_00, true)]
    [InlineData(-1_119_99, false)]
    [InlineData(-3_360_01, false)]
    [InlineData(2_000_00, false)]
    public void What_it_paid_at_another_amount_is_the_items_too(long paid, bool isTaken)
    {
        List<Candidate> monthly = [.. Enumerable.Range(1, 12).Select(m => Paid(m, paid) with { Date = new(2026, m, 14) })];

        Assert.Equal(isTaken ? 12 : 0, PlanBuilder.LikeItems([Item(RecurringKind.Bill, -2_240_00)], monthly, Usual.Match).Count);
    }

    /// <summary>Two policies with one insurer, $100 and $140 a month, that were $90 and $125 before. Each pays its own, and a third payment of the month is other money.</summary>
    [Fact]
    public void Of_two_items_with_the_same_words_each_has_the_nearest_amount_and_no_more_than_one_a_time()
    {
        var (small, large) = (Item(RecurringKind.Bill, -100_00), Item(RecurringKind.Bill, -140_00));
        List<Candidate> paid = [.. Enumerable.Range(1, 12).SelectMany(m => new[] { Paid(m, -90_00), Paid(m, -125_00), Paid(m, -90_00) with { Date = new(2026, m, 7) } })];

        var taken = PlanBuilder.AtAnotherAmount([large, small], paid, new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>());

        Assert.Equal(24, taken.Count);
        Assert.All(taken, t => Assert.Equal(t.Item == small.Id ? -90_00 : -125_00, paid.Single(p => p.Id == t.Id).AmountCents));
        Assert.All(taken, t => Assert.Equal(5, t.On.Day));
    }

    /// <summary>A pay of $4,000 that went to the old bank up to September, and to another since; or half of one, that the other bank always had too.</summary>
    [Theory]
    [InlineData(10, 4_000_00, 3)]
    [InlineData(1, 4_000_00, 0)]
    [InlineData(10, 4_200_00, 3)]
    [InlineData(10, 4_240_00, 3)]
    [InlineData(1, 4_240_00, 0)]
    [InlineData(10, 6_000_00, 3)]
    [InlineData(10, 6_000_01, 0)]
    [InlineData(10, 4_000_00, 0, true)]
    [InlineData(10, 4_000_00, 0, false, true)]
    public void What_moved_to_another_account_is_the_items_and_a_twin_is_not(int from, long cents, int taken, bool isClosed = false, bool isOver = false)
    {
        var item = Item(RecurringKind.Income, 4_000_00);
        (item.FirstDue, item.LastDue, item.Account.ClosedOn) = (new(2026, 1, 5), isOver ? new(2026, 12, 31) : null, isClosed ? new(2026, 12, 1) : null);
        List<Candidate> own = [.. Enumerable.Range(1, 9).Select(m => Paid(m, 4_000_00))], other = [.. Enumerable.Range(from, 13 - from).Select(m => Paid(m, cents) with { AccountId = Savings })];

        var found = PlanBuilder.OnAnotherAccount([item], [.. own, .. other], own.Select(p => p.Id).ToHashSet(), own.Select(p => (item.Id, (DateOnly?)p.Date)).ToHashSet(), Usual.Match);

        Assert.Equal(other.TakeLast(taken).Select(p => p.Id), found.Select(f => f.Id));
    }

    /// <summary>Another pay came in to the new bank for the first time, and the next month had two: which is the item's nobody can say, unless one of the amounts goes on.</summary>
    [Fact]
    public void Of_several_on_another_account_it_is_the_one_whose_amount_goes_on()
    {
        var item = Item(RecurringKind.Income, 4_000_00);
        item.FirstDue = new(2026, 1, 5);
        List<Candidate> own = [.. Enumerable.Range(1, 9).Select(m => Paid(m, 4_000_00))], pay = [.. Enumerable.Range(10, 3).Select(m => Paid(m, 4_240_00) with { AccountId = Savings })];
        List<Candidate> others = [.. Enumerable.Range(10, 3).Select(m => Paid(m, 3_800_00 + (m * 10_00)) with { AccountId = Savings })];

        var found = PlanBuilder.OnAnotherAccount([item], [.. own, .. pay, .. others], own.Select(p => p.Id).ToHashSet(), own.Select(p => (item.Id, (DateOnly?)p.Date)).ToHashSet(), Usual.Match);

        Assert.Equal(pay.Select(p => p.Id), found.Select(f => f.Id).OrderBy(id => pay.FindIndex(p => p.Id == id)));
    }

    /// <summary>Weekly from a Monday in October.</summary>
    private static RecurringItemEntity Weekly(long cents)
    {
        var item = Item(RecurringKind.Bill, cents);
        (item.Frequency, item.FirstDue, item.Amounts[0].From) = (Frequency.Weekly, new(2026, 10, 5), new(2026, 10, 5));
        return item;
    }

    /// <summary>
    /// The week's food, twice a week and never the same, at the place that now delivers a box for $90 a week too. The box began two weeks ago, or is only in the plan. It used to stand for the food
    /// of every week before, $67 a week.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void A_new_box_does_not_stand_for_the_other_things_bought_there(int boxes)
    {
        var item = Weekly(-90_00);
        List<Candidate> food = [.. Enumerable.Range(0, 12).SelectMany(w => new[] { On(w, 1, -61_00 - (w * 3_17)), On(w, 3, -128_00 + (w * 2_41)) })], box = [.. Enumerable.Range(12 - boxes, boxes).Select(w => On(w, 0, -90_00))];

        var found = PlanBuilder.AtAnotherAmount([item], [.. food, .. box], box.Select(b => b.Id).ToHashSet(), box.Select(b => (item.Id, (DateOnly?)b.Date)).ToHashSet(), new(2026, 12, 27));

        Assert.Empty(found);

        static Candidate On(int week, int day, long cents) => new(Guid.NewGuid(), Everyday, new DateOnly(2026, 10, 5).AddDays((7 * week) + day), cents, "ANY WORDS");
    }

    /// <summary>A box that was $90 and is $100 now, the day after it is due, with other things for about $130 on the day itself: the 90 is its old price.</summary>
    [Fact]
    public void The_amount_that_keeps_coming_goes_before_the_nearest_day()
    {
        var first = new DateOnly(2026, 10, 5);
        List<Candidate> box = [.. Enumerable.Range(0, 12).Select(w => new Candidate(Guid.NewGuid(), Everyday, first.AddDays((7 * w) + 1), -90_00, "ANY WORDS"))];
        List<Candidate> other = [.. Enumerable.Range(0, 12).Select(w => new Candidate(Guid.NewGuid(), Everyday, first.AddDays(7 * w), -130_00 - (w * 1_13), "ANY WORDS"))];

        var found = PlanBuilder.AtAnotherAmount([Weekly(-100_00)], [.. other, .. box], new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>());

        Assert.Equal(box.Select(b => b.Id).Order(), found.Select(f => f.Id).Order());
    }

    /// <summary>A plan of $100 a month from 5 January, and $120 with the same words once: nine days before it is another thing, and four days before it is that plan.</summary>
    [Theory]
    [InlineData(27, false)]
    [InlineData(31, false)]
    [InlineData(32, true)]
    public void A_date_still_to_come_takes_nothing_from_long_before(int day, bool isTaken)
    {
        var paid = new Candidate(Guid.NewGuid(), Everyday, new DateOnly(2026, 11, 30).AddDays(day), -120_00, "ANY WORDS");

        Assert.Equal(isTaken ? 1 : 0, PlanBuilder.AtAnotherAmount([Item(RecurringKind.Bill, -100_00)], [paid], new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>(), new(2027, 1, 3)).Count);
    }

    /// <summary>What someone answered about counts as they said, so no item takes it for a guess.</summary>
    [Fact]
    public void One_with_an_answer_is_left_alone()
    {
        List<Candidate> monthly = [.. Enumerable.Range(1, 12).Select(m => Paid(m, -2_000_00))];

        Assert.DoesNotContain(monthly[4].Id, PlanBuilder.LikeItems([Item(RecurringKind.Bill, -2_240_00)], monthly, Usual.Match, id => id == monthly[4].Id));
        // At its own amount it is the item's all the same.
        Assert.Contains(monthly[4].Id, PlanBuilder.LikeItems([Item(RecurringKind.Bill, -2_000_00)], monthly, Usual.Match, id => id == monthly[4].Id));
    }

    /// <summary>
    /// The same with one shop a week, which no date shows: $67 a week beside a box of $90, or $117 beside one of $150. $54 and $93 a week of it used to be gone. A box that was $80 before is still the item's, and
    /// so is a monthly bill that came once.
    /// </summary>
    [Theory]
    [InlineData(-90_00, -61_00, 1_17)]
    [InlineData(-150_00, -108_00, 1_53)]
    [InlineData(-90_00, -80_00, 0)]
    public void One_shop_a_week_is_not_a_new_box(long box, long food, long more)
    {
        List<Candidate> paid = [.. Enumerable.Range(0, 12).Select(w => new Candidate(Guid.NewGuid(), Everyday, new DateOnly(2026, 10, 5).AddDays((7 * w) + 1), food - (w * more), "ANY WORDS"))];

        Assert.Equal(more == 0 ? 12 : 0, PlanBuilder.AtAnotherAmount([Weekly(box)], paid, new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>(), new(2026, 12, 27)).Count);
        Assert.Single(PlanBuilder.AtAnotherAmount([Item(RecurringKind.Bill, -90_00)], [Paid(12, -80_00)], new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>(), new(2026, 12, 27)));
    }

    /// <summary>A pay of $2,000 each fortnight, and the item has $2,100. The one due on 1 January came on 27 December, five days early, or nine: that far is another thing.</summary>
    [Theory]
    [InlineData(27, 5)]
    [InlineData(24, 4)]
    public void A_pay_before_the_holidays_is_the_one_due_after_them(int day, int taken)
    {
        var item = Item(RecurringKind.Income, 2_100_00);
        (item.Frequency, item.FirstDue, item.Amounts[0].From) = (Frequency.Fortnightly, new(2026, 11, 6), new(2026, 11, 6));
        List<Candidate> paid = [.. new DateOnly[] { new(2026, 11, 6), new(2026, 11, 20), new(2026, 12, 4), new(2026, 12, 18), new(2026, 12, day) }.Select(d => new Candidate(Guid.NewGuid(), Everyday, d, 2_000_00, "ANY WORDS"))];

        Assert.Equal(paid.Take(taken).Select(p => p.Id).Order(), PlanBuilder.AtAnotherAmount([item], paid, new HashSet<Guid>(), new HashSet<(Guid, DateOnly?)>(), new(2026, 12, 27)).Select(f => f.Id).Order());
    }

    /// <summary>A box of $480 that has been $560 the last seven times; or once, which may be an exception; or then $480 again.</summary>
    [Theory]
    [InlineData(7, false, 7)]
    [InlineData(2, false, 2)]
    [InlineData(1, false, null)]
    [InlineData(7, true, null)]
    public void The_household_is_told_what_an_item_comes_to_now(int times, bool isBack, int? told)
    {
        var item = Weekly(-480_00);
        var stood = Enumerable.Range(0, times).Select(w => new DateOnly(2026, 11, 2).AddDays(7 * w)).Select(d => new PlanBuilder.StoodFor(item.Id, d, d, Guid.NewGuid(), -560_00)).ToList();
        List<DateOnly> paid = [new(2026, 10, 26), .. stood.Select(s => s.On)];
        if (isBack) paid.Add(new(2026, 12, 21));

        var now = PlanBuilder.NowComesTo(item, stood, paid, new(2026, 12, 28));

        Assert.Equal(told, now?.Times);
        if (now is { } said) Assert.Equal(stood[^1], said.Latest);
        // Someone has said what it is from January.
        item.Amounts.Add(new() { ItemId = item.Id, From = new(2027, 1, 4), AmountCents = -570_00 });
        Assert.Null(PlanBuilder.NowComesTo(item, stood, paid, new(2027, 1, 4)));
    }

    /// <summary>Thirteen of $480, and then the item was entered at the new price of $560: nobody is told to go back. Nor of a power bill, which is another amount each time.</summary>
    [Fact]
    public void A_new_price_and_a_bill_that_varies_say_nothing()
    {
        var item = Item(RecurringKind.Bill, -560_00);
        var stood = Enumerable.Range(0, 13).Select(w => new DateOnly(2026, 9, 28).AddDays(7 * w)).Select(d => new PlanBuilder.StoodFor(item.Id, d, d, Guid.NewGuid(), -480_00)).ToList();
        Assert.Null(PlanBuilder.NowComesTo(item, stood, stood.Select(s => s.On), new(2026, 12, 28)));

        item.Amounts[0].From = new(2026, 1, 5);
        Assert.Equal(13, PlanBuilder.NowComesTo(item, stood, stood.Select(s => s.On), new(2026, 12, 28))?.Times);
        var power = stood.Select((s, i) => s with { Cents = -400_00 - (i * 7_13) }).ToList();
        Assert.Null(PlanBuilder.NowComesTo(item, power, power.Select(s => s.On), new(2026, 12, 28)));
    }

    /// <summary>When the item's own amount was paid that month, another with its words is besides it.</summary>
    [Fact]
    public void One_that_was_paid_as_planned_takes_no_other()
    {
        List<Candidate> paid = [.. Enumerable.Range(1, 12).SelectMany(m => new[] { Paid(m, -100_00), Paid(m, -90_00) with { Date = new(2026, m, 12) } })];

        Assert.Equal(paid.Where(p => p.AmountCents == -100_00).Select(p => p.Id).Order(), PlanBuilder.LikeItems([Item(RecurringKind.Bill, -100_00)], paid, Usual.Match).Order());
    }

    /// <summary>Every kind there is, so a new one is held to it too: an assistant's answer has the kind and the name, and no sentence, since those have single payments in them.</summary>
    [Fact]
    public void An_assistant_has_no_sentence_of_any_kind()
    {
        ForecastGapKind[] never =
        [
            ForecastGapKind.PayWithoutPerson, ForecastGapKind.NoPayDetails, ForecastGapKind.PayAmountNotUsed, ForecastGapKind.SuperLeftOut, ForecastGapKind.RentalInterestLeftOut,
            ForecastGapKind.RentalInterestFromHistory, ForecastGapKind.EarnedBeforeLeftOut,
        ];
        foreach (var kind in Enum.GetValues<ForecastGapKind>())
        {
            var gap = new Gap(kind, "Joint", "One payment of $900.00 counts for less than it was.", Everyday, WeeklyCents: 123_00) { OneOffs = [new(new(2026, 11, 3), 900_00, default, "Fuel", Everyday)], Unsure = [new(new(2026, 11, 4), 24_000_00, default, "Car", Everyday)] };

            var told = PlanBuilder.ForAssistant([gap]);

            Assert.Equal(never.Contains(kind) ? 0 : 1, told.Count);
            Assert.All(told, g => Assert.Equal((kind, "Joint", "", 0, 0, 123_00, Everyday), (g.Kind, g.Name, g.Message, g.OneOffs.Count, g.Unsure.Count, g.WeeklyCents, g.AccountId)));
        }
    }

    /// <summary>
    /// A fortnightly pay of $3,571.43 for two years, and only the $4,000 since a rise of 12% entered. The older ones are the item's, so the likely range is as wide as without them. Taken for other money in
    /// that stopped, they made it several times as wide.
    /// </summary>
    [Fact]
    public void Pays_from_before_a_rise_do_not_widen_the_likely_range()
    {
        var house = new YearsAhead("steady", 104, 7, isPayPlanned: true);
        var item = Item(RecurringKind.Income, 4_000_00);
        (item.Frequency, item.FirstDue, item.Amounts[0].From) = (Frequency.Fortnightly, house.Today.AddDays(3), house.Today.AddDays(3));
        List<Candidate> pays = [.. Enumerable.Range(0, 44).Select(f => new Candidate(Guid.NewGuid(), Everyday, house.Today.AddDays(3 - (14 * (8 + f))), 3_571_43, "ANY WORDS"))];

        var taken = PlanBuilder.LikeItems([item], pays, Usual.Match);

        Assert.Equal(pays.Select(p => p.Id).Order(), taken.Order());
        long HalfWith(IEnumerable<Candidate> some) => SignalFinder.Find([.. house.Flows, new("", false, [.. some.Select(p => new Payment(p.Id, Everyday, p.Date, p.AmountCents, p.MatchText))],
            house.Flows[0].Weeks, house.Since)], house.Records).Likely!.Half(364);
        Assert.Equal(HalfWith([]), HalfWith(pays.Where(p => !taken.Contains(p.Id))));
        Assert.True(HalfWith(pays) > 3 * HalfWith([]));
    }

    /// <summary>A yearly insurance of $2,000 on 5 January: another company had it a year before, at another price and by other days. It is this item's only when it is about as much, in its category and near its date.</summary>
    [Theory]
    [InlineData(-1_700_00, 12, "OTHER INSURER", true, true)]
    [InlineData(-2_500_00, -20, "OTHER INSURER", true, true)]
    [InlineData(-1_499_99, 0, "OTHER INSURER", true, false)]
    [InlineData(-1_700_00, 32, "OTHER INSURER", true, false)]
    [InlineData(-1_700_00, 0, "OTHER INSURER", false, false)]
    [InlineData(1_700_00, 0, "OTHER INSURER", true, false)]
    [InlineData(-4_400_00, 0, "ANY WORDS", true, true)]
    [InlineData(-6_000_01, 0, "ANY WORDS", true, false)]
    public void A_yearly_bill_under_other_words_is_the_items_when_its_category_says_so(long paid, int late, string words, bool isSame, bool isTaken)
    {
        var item = Item(RecurringKind.Bill, -2_000_00);
        (item.Frequency, item.CategoryId) = (Frequency.Yearly, Guid.NewGuid());
        var before = new Candidate(Guid.NewGuid(), Savings, new DateOnly(2026, 1, 5).AddDays(late), paid, words);
        var last = new Candidate(Guid.NewGuid(), Savings, new DateOnly(2026, 9, 1), -5_00, "ANY SHOP");
        var categories = new Dictionary<Guid, Guid> { [before.Id] = isSame ? item.CategoryId.Value : Guid.NewGuid(), [last.Id] = item.CategoryId.Value };

        Assert.Equal(isTaken ? [before.Id] : [], PlanBuilder.LikeItems([item], [before, last], Usual.Match, null, categories));
        // Not when someone answered about it, nor for one that comes often.
        Assert.Empty(PlanBuilder.LikeItems([item], [before, last], Usual.Match, id => id == before.Id, categories));
        item.Frequency = Frequency.Monthly;
        if (words == "OTHER INSURER") Assert.Empty(PlanBuilder.LikeItems([item], [before, last], Usual.Match, null, categories));
    }

    /// <summary>One that looks like an item's isn't said to be like nothing, nor to be added again.</summary>
    [Fact]
    public void A_one_off_that_looks_like_an_items_is_told_as_that()
    {
        Assert.Equal("One payment of $900.00 is far bigger than the rest since 28 September, and nothing like it is in your records, so it isn't repeated in the forecast. If it will come again, add it as a bill.",
            PlanBuilder.LeftOutText([900_00], [], [], "28 September", "a bill"));
        const string Theirs = "One payment of $1,700.00 looks like Car insurance, which is in the forecast by itself, so it isn't repeated. If it is that, change the item's words to the payment's.";
        Assert.Equal(Theirs, PlanBuilder.LeftOutText([], [], [(1_700_00, "Car insurance")], "28 September", "a bill"));
        Assert.EndsWith("If it will come again, add it as a bill. " + Theirs, PlanBuilder.LeftOutText([], [900_00], [(1_700_00, "Car insurance")], "28 September", "a bill"));
    }

    [Fact]
    public void Which_categories_go_by_the_last_year_is_told_with_what_changed_in_them()
    {
        Assert.Equal("", PlanBuilder.ByYearText([]));
        Assert.Equal(". School goes by the last twelve full months instead, as if what ended or began in them had been so all year", PlanBuilder.ByYearText([("School", true)]));
        Assert.Equal(". Insurance and what has no category go by the last twelve full months instead, as these weeks say too little of a year of them. School goes by the last twelve full months instead, as if what ended or began in them had been so all year",
            PlanBuilder.ByYearText([("Insurance", false), ("School", true), ("", false)]));
        Assert.StartsWith(". A, B, C and 2 more go by", PlanBuilder.ByYearText([("A", false), ("B", false), ("C", false), ("D", false), ("E", false)]));
    }
}
