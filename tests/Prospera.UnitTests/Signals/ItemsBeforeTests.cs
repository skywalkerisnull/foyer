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
