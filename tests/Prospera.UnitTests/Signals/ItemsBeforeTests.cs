using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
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
    [InlineData(10, 4_200_01, 0)]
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
}
