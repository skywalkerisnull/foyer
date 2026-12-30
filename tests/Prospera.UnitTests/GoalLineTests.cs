using Prospera.Contracts.V1;
using Prospera.Server.Goals;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public sealed class GoalLineTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100_00, 0, 0)]
    [InlineData(150_00, 50_00, 2_500)]
    [InlineData(299_99, 199_99, 9_999)]
    [InlineData(300_00, 200_00, 10_000)]
    [InlineData(900_00, 200_00, 10_000)]
    [InlineData(-50_00, 0, 0)]
    public void Saving_counts_what_is_above_the_earlier_goals(long balance, long saved, int progress)
    {
        var line = new GoalLine(100_00, 300_00, IsDebt: false);
        Assert.Equal((saved, progress), (line.Amount(balance), line.ProgressBp(balance)));
    }

    [Theory]
    [InlineData(-10_000_00, 10_000_00, 0)]
    [InlineData(-12_000_00, 12_000_00, 0)]
    [InlineData(-7_500_00, 7_500_00, 2_500)]
    [InlineData(0, 0, 10_000)]
    public void A_debt_counts_down_from_what_was_first_owed(long balance, long owed, int progress)
    {
        var line = new GoalLine(-10_000_00, 0, IsDebt: true);
        Assert.Equal((owed, progress), (line.Amount(balance), line.ProgressBp(balance)));
    }

    [Fact]
    public void A_pace_reaches_the_goal_on_the_first_day_that_has_enough()
    {
        var line = new GoalLine(0, 1_000_00, IsDebt: false);

        // $90 in 90 days is a dollar a day, and $100 is missing.
        Assert.Equal(Today.AddDays(100), line.PaceDate(900_00, 90_00, 90, Today));
        Assert.Equal(999_00, line.AtPace(900_00, 90_00, 90, 99));
        Assert.Equal(1_000_00, line.AtPace(900_00, 90_00, 90, 500));
        Assert.Equal(Today, line.PaceDate(1_000_00, -5, 90, Today));
        Assert.Null(line.PaceDate(900_00, 0, 90, Today));
        Assert.Null(line.PaceDate(900_00, -90_00, 90, Today));
        // Longer than ten years isn't said.
        Assert.Null(line.PaceDate(900_00, 1, 90, Today));
        Assert.Equal(30_41, GoalLine.Monthly(90_00, 90));
    }

    [Fact]
    public void What_more_a_week_makes_up_the_shortfall()
    {
        Assert.Equal(10_00, GoalLine.ExtraWeekly(100_00, Today, Today.AddDays(70)));
        Assert.Equal(1_01, GoalLine.ExtraWeekly(10_01, Today, Today.AddDays(70)));
        Assert.Equal(0, GoalLine.ExtraWeekly(100_00, Today, Today));
        Assert.Equal(0, GoalLine.ExtraWeekly(0, Today, Today.AddDays(70)));
    }

    [Fact]
    public void Words_dont_claim_a_forecast_there_isnt_or_a_shortfall_of_nothing()
    {
        var goal = new GoalProgress { Goal = new() { TargetCents = 1_000_00, TargetDate = new() { Year = 2026, Month = 12, Day = 1 } }, Status = GoalStatus.Behind, ShortCents = 40 };
        Assert.Equal("It was wanted by 1 Dec 2026, and $1 is still to go.", GoalText.Outlook(goal, Today));

        goal.Forecast.Add(new GoalPoint());
        (goal.Goal.TargetDate, goal.ExtraWeeklyCents) = (new() { Year = 2027, Month = 6, Day = 30 }, 2);
        Assert.StartsWith("The forecast is $1 short on 30 Jun 2027.", GoalText.Outlook(goal, Today), StringComparison.Ordinal);
        (goal.Goal.TargetDate, goal.Goal.EnvelopeId) = (new() { Year = 2026, Month = 12, Day = 25 }, "e");
        Assert.Equal("Due today", GoalText.Status(goal, Today));
        Assert.StartsWith("It is wanted today, and $1 is still to go.", GoalText.Outlook(goal, Today), StringComparison.Ordinal);
    }

    [Fact]
    public void Words_say_what_is_missing_and_what_would_make_it_up()
    {
        static Google.Type.Date On(int year, int month, int day) => new() { Year = year, Month = month, Day = day };
        var goal = new GoalProgress
        {
            Goal = new() { TargetCents = 1_000_00, TargetDate = On(2027, 6, 30) }, Status = GoalStatus.Behind, ShortCents = 300_00, ExtraWeeklyCents = 11_42, ForecastDate = On(2027, 9, 30),
            PaceKnown = true, PaceMonthlyCents = -20_00, Forecast = { new GoalPoint { Date = On(2027, 6, 30), AmountCents = 700_00 } },
        };

        Assert.Equal("The forecast is $300 short on 30 Jun 2027. About $12 more a week would make that up. As things are, the forecast gets there by the end of September 2027.", GoalText.Outlook(goal, Today));
        Assert.Equal("Lately the account falls by about $20 a month. That pace doesn't get there within ten years.", GoalText.Pace(goal));
        Assert.Equal("Behind", GoalText.Status(goal, Today));
        goal.Goal.TargetDate = On(2026, 12, 1);
        Assert.Equal("Date passed", GoalText.Status(goal, Today));
        (goal.Status, goal.IsDebt, goal.Goal.TargetCents) = (GoalStatus.Reached, true, 0);
        Assert.Equal("Paid off", GoalText.Status(goal, Today));
    }

    /// <summary>"$0 of $9,000. $6 more a week makes it" read as if $6 a week made $9,000: the sum counts what is already on its way there.</summary>
    [Fact]
    public async Task What_more_a_week_makes_it_says_what_it_comes_on_top_of()
    {
        var goal = new GoalProgress
        {
            Goal = new() { Id = "g", Name = "A trip", TargetCents = 9_000_00, TargetDate = new() { Year = 2029, Month = 1, Day = 31 } }, Status = GoalStatus.Behind, ShortCents = 600_00, ExtraWeeklyCents = 5_51,
        };
        Task<string> RowAsync() => Rendering.RenderAsync<Prospera.Server.Web.Components.Home.GoalRow>(new() { ["Goal"] = goal, ["Today"] = Today });

        Assert.Contains("$0 of $9,000. On top of what's forecast, $6 more a week makes it by 31 Jan 2029", await RowAsync(), StringComparison.Ordinal);
        Assert.Equal("On top of what's forecast, $6 more a week makes it by 31 Jan 2029", GoalText.Next(goal, Today));
        goal.Goal.EnvelopeId = "e";
        Assert.Contains("$0 of $9,000. On top of your plan, $6 more a week makes it by 31 Jan 2029", await RowAsync(), StringComparison.Ordinal);
    }
}
