using Mise.Contracts.Plans.V1;
using Mise.Server.Data;
using Mise.Server.Plans;

namespace Mise.UnitTests.Plans;

/// <summary>Which day a meal can be cooked ahead on (ADR-0019), and what becomes of that as it moves.</summary>
public class CookAheadsTests
{
    private static DateOnly Dec(int day) => new(2026, 12, day);
    private static readonly DateOnly Sunday = Dec(20), Monday = Dec(21), Friday = Dec(25);

    [Theory]
    [InlineData(20, null)]
    [InlineData(18, null)]
    [InlineData(21, "Choose a day before the meal's.")]
    [InlineData(22, "Choose a day before the meal's.")]
    [InlineData(17, "That's too long before Monday. Kept in the fridge for up to 3 days; cook it for the freezer to go earlier.")]
    public void It_is_before_the_meal_and_no_longer_than_the_fridge_keeps_it(int cook, string? why) => Assert.Equal(why, CookAheads.Problem(Dec(cook), Monday, Dec(10), 3));

    [Fact]
    public void A_day_gone_by_is_refused_and_today_is_not()
    {
        Assert.Equal("That day's gone by.", CookAheads.Problem(Dec(19), Monday, Sunday, 5));
        Assert.Null(CookAheads.Problem(Sunday, Monday, Sunday, 5));
    }

    [Fact]
    public void The_days_offered_say_why_they_stop_where_they_do()
    {
        // The fridge leaves days out.
        Assert.Equal([Dec(16), Dec(17), Dec(18), Dec(19), Sunday], CookAheads.Days(Monday, Dec(10), 5, 6));
        Assert.Equal("Kept in the fridge for up to 5 days; cook it for the freezer to go earlier.", CookAheads.WhyNotSooner(Monday, Dec(10), 5, 6));
        // Only days gone by are left out, so there's nothing to explain.
        Assert.Equal([Dec(19), Sunday], CookAheads.Days(Monday, Dec(19), 5, 6));
        Assert.Null(CookAheads.WhyNotSooner(Monday, Dec(19), 5, 6));
        // Friday's leftovers hold it back.
        Assert.Equal([Dec(19), Sunday], CookAheads.Days(Monday, Dec(10), 5, 6, Friday));
        Assert.Equal("Leftovers are eaten within 6 days of cooking, and the last are on Friday.", CookAheads.WhyNotSooner(Monday, Dec(10), 5, 6, Friday));
        // Eaten today: no day is left.
        Assert.Empty(CookAheads.Days(Monday, Monday, 5, 6));
    }

    [Fact]
    public void Its_leftovers_come_after_it_is_cooked_and_not_too_long_after()
    {
        Assert.Null(CookAheads.LeftoversProblem(Sunday, [Dec(22), Friday], 5));
        Assert.Equal("Its leftovers on Friday would be 6 days after it's cooked, and 5 days is the most. Cook it later, or take those off first.", CookAheads.LeftoversProblem(Dec(19), [Dec(22), Friday], 5));
        Assert.StartsWith("Its leftovers are on Monday, and they come after it's cooked.", CookAheads.LeftoversProblem(Monday, [Monday, Dec(22)], 5), StringComparison.Ordinal);
    }

    [Fact]
    public void Moving_keeps_the_day_while_it_still_does_else_the_day_before_else_none()
    {
        Assert.Equal(Sunday, CookAheads.AfterMove(Sunday, Dec(22), false, Dec(18), 3));
        Assert.Equal(Dec(24), CookAheads.AfterMove(Sunday, Friday, false, Dec(18), 3));
        Assert.Equal(Dec(18), CookAheads.AfterMove(Sunday, Dec(19), false, Dec(18), 3));
        Assert.Null(CookAheads.AfterMove(Sunday, Dec(18), false, Dec(18), 3));
        Assert.Null(CookAheads.AfterMove(null, Friday, false, Dec(18), 3));
    }

    [Fact]
    public void One_that_has_been_cooked_keeps_the_day_it_really_was()
    {
        Assert.Equal(Sunday, CookAheads.AfterMove(Sunday, Friday, true, Dec(22), 3));
        Assert.Null(CookAheads.AfterMove(Sunday, Sunday, true, Dec(20), 3));
        Assert.Equal(Sunday, CookAheads.ReallyCooked(Monday, Sunday));
        Assert.Null(CookAheads.ReallyCooked(Monday, Monday));
        Assert.Null(CookAheads.ReallyCooked(new DateOnly(2027, 2, 1), Sunday));
    }

    [Fact]
    public void Only_a_planned_meal_with_something_to_cook_can_be()
    {
        static MealEntryEntity Meal(Action<MealEntryEntity>? change = null)
        {
            var meal = new MealEntryEntity { Id = Guid.NewGuid(), Date = Monday, Status = (short)MealEntryStatus.Planned, Kind = (short)MealKind.Recipe };
            change?.Invoke(meal);
            return meal;
        }

        Assert.Null(CookAheads.Refusal(Meal(), true));
        Assert.Equal(CookAheads.NothingToCook, CookAheads.Refusal(Meal(), false));
        Assert.Equal(CookAheads.SayOfMeal, CookAheads.Refusal(Meal(m => m.WithEntryId = Guid.NewGuid()), true));
        Assert.Equal("That meal is already cooked.", CookAheads.Refusal(Meal(m => m.Cooked = true), true));
        Assert.Equal("Pick an option before saying when to cook it.", CookAheads.Refusal(Meal(m => m.Status = (short)MealEntryStatus.Candidate), true));
    }

    [Fact]
    public void Cooked_ahead_of_them_all_the_days_count_from_then()
    {
        List<BatchDay> lunches = [.. Enumerable.Range(21, 5).Select(d => new BatchDay(Dec(d), MealSlot.Lunch))];
        // Cooked on Monday, Friday is four days on; on Sunday, so is Thursday.
        Assert.Equal([false, false, false, false, true], MealBatches.Plan(MealKind.Recipe, true, lunches, 3).Select(p => p.PastFridge));
        Assert.Equal([false, false, false, true, true], MealBatches.Plan(MealKind.Recipe, true, lunches, 3, Sunday).Select(p => p.PastFridge));
        Assert.Null(MealBatches.CookOnceProblem(lunches, 4));
        Assert.Contains("Friday 25 is 5 days on", MealBatches.CookOnceProblem(lunches, 4, Sunday), StringComparison.Ordinal);
        // Two meals of it on one day are fine when it's cooked before both.
        List<BatchDay> twice = [new(Monday, MealSlot.Lunch), new(Monday, MealSlot.Dinner)];
        Assert.NotNull(MealBatches.CookOnceProblem(twice, 5));
        Assert.Null(MealBatches.CookOnceProblem(twice, 5, Sunday));
    }
}
