using Google.Type;
using Prospera.Contracts.V1;
using Prospera.Server.Web;
using Prospera.Server.Web.Components.Forecast;
using static Prospera.UnitTests.Rendering;

namespace Prospera.UnitTests;

/// <summary>What "Make this more accurate" says of how the averages were made.</summary>
public class ForecastDetailsTests
{
    private static Date Day(int year, int month, int day) => new() { Year = year, Month = month, Day = day };

    private static Task<string> StepsAsync(params ForecastGap[] gaps) => RenderAsync<NextSteps>(new() { ["Gaps"] = gaps, ["Names"] = new HouseholdNames([], [], [], []) });

    [Fact]
    public async Task Each_one_off_is_there_with_its_day_and_why()
    {
        var gap = new ForecastGap
        {
            Kind = ForecastGapKind.OneOffSpendingLeftOut, Name = "Joint", Message = "Two payments aren't repeated.",
            OneOffs = { new ForecastOneOff { Date = Day(2026, 11, 3), Cents = 24_000_00 }, new ForecastOneOff { Date = Day(2026, 12, 1), Cents = 900_00, Category = "Fuel", Unusual = true } },
        };

        var html = await StepsAsync(gap);

        Assert.Contains("$24,000.00 on 3 November 2026: far bigger than the rest", html);
        Assert.Contains("$900.00 on 1 December 2026, Fuel: far more than usual for its category", html);
        // A transfer has no category.
        var moved = await StepsAsync(new ForecastGap { Kind = ForecastGapKind.OneOffTransferLeftOut, Name = "Savings", Message = "It isn't repeated.", OneOffs = { new ForecastOneOff { Date = Day(2026, 12, 1), Cents = 900_00, Unusual = true } } });
        Assert.Contains("$900.00 on 1 December 2026: far more than usual between these accounts", moved);
        Assert.DoesNotContain("category", moved);
        // More than a few are folded away.
        gap.OneOffs.Add(gap.OneOffs.Clone());
        Assert.Contains("<summary>Show all 4</summary>", await StepsAsync(gap));
    }

    /// <summary>The form of the item has the amount of its latest payment in it, by that one's id: no amount is in an address.</summary>
    [Fact]
    public async Task An_item_that_comes_to_another_amount_has_a_way_to_take_it()
    {
        var html = await StepsAsync(new ForecastGap { Kind = ForecastGapKind.ItemAmountChanged, Name = "Any box", ItemId = "an-item", LatestTransactionId = "a-payment", Message = "The last 7 were $560.00; this item says $480.00, and the forecast goes on with that." });

        Assert.Contains("The last 7 were $560.00; this item says $480.00", html);
        Assert.Contains("href=\"/prospera/recurring/an-item/edit?as=a-payment\"", html);
        Assert.Contains(">Change its amount</a>", html);
        Assert.Contains("href=\"/prospera/recurring/an-item/edit?varies=true\"", html);
        Assert.Contains(">It varies</a>", html);
    }

    [Fact]
    public async Task How_well_it_would_have_done_is_folded_away_with_each_way()
    {
        var hindsight = new ForecastHindsight
        {
            Days = 12,
            Ways =
            {
                new HindsightWay { Kind = HindsightKind.PlainAverage, WeeklyOffCents = 210_40 }, new HindsightWay { Kind = HindsightKind.SeldomAndLarge, Used = true, WeeklyOffCents = 130_00 },
                new HindsightWay { Kind = HindsightKind.UsualSizes, Used = true, Since = Day(2026, 8, 3), WeeklyOffCents = 120_00 },
            },
        };

        var html = await RenderAsync<HowWell>(new() { ["Of"] = hindsight });

        Assert.StartsWith("<details class=\"data-table\"><summary>How well this would have done</summary>", html);
        foreach (var said in new[] { "On 12 days", "$210", "Only to compare", "$120", "Yes, since 3 Aug 2026" }) Assert.Contains(said, html);
        Assert.Equal("", await RenderAsync<HowWell>(new() { ["Of"] = null }));
    }
}
