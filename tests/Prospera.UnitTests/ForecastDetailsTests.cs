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
        // More than a few are folded away.
        gap.OneOffs.Add(gap.OneOffs.Clone());
        Assert.Contains("<summary>Show all 4</summary>", await StepsAsync(gap));
    }

    [Fact]
    public async Task A_change_is_said_with_the_weeks_it_goes_by()
    {
        var html = await StepsAsync(new ForecastGap
        {
            Kind = ForecastGapKind.LevelChanged, Name = "Rent", WeeklyCents = 600_00, WeeklyBeforeCents = 500_00, ChangedOn = Day(2026, 11, 23), HistoryFrom = Day(2026, 11, 23), HistoryTo = Day(2026, 12, 27),
            AccountId = "abc", Message = "Rent went from about $500 a week to $600 in the week of 23 November 2026, so the forecast goes by the weeks since.",
        });

        Assert.Contains("Changed: Rent", html);
        Assert.Contains("$600 a week, over 23 Nov 2026 to 27 Dec 2026", html);
        Assert.Contains("Where an amount changed for good, only the weeks since count.", html);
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
                new HindsightWay { Kind = HindsightKind.UsualSizes, Used = true, Since = Day(2026, 8, 3), WeeklyOffCents = 120_00 }, new HindsightWay { Kind = HindsightKind.Levels, WeeklyOffCents = 140_00, Since = Day(2026, 9, 28) },
            },
        };

        var html = await RenderAsync<HowWell>(new() { ["Of"] = hindsight });

        Assert.StartsWith("<details class=\"data-table\"><summary>How well this would have done</summary>", html);
        foreach (var said in new[] { "On 12 days", "$210", "Only to compare", "$120", "Yes, since 3 Aug 2026", "No, since 28 Sep 2026" }) Assert.Contains(said, html);
        Assert.Equal("", await RenderAsync<HowWell>(new() { ["Of"] = null }));
    }
}
