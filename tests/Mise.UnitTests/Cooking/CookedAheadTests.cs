using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.UnitTests.Cooking;

/// <summary>A recipe cooked ahead of the day it's eaten (ADR-0019), and two things wanting the oven at once.</summary>
public class CookedAheadTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 20, hour, minute, 0, TimeSpan.FromHours(10));

    private static RecipeStep Step(string text, int minutes = 0, int celsius = 0) => new()
    {
        Text = text, Timing = new StepTiming { Kind = minutes > 0 ? StepTimingKind.Fixed : StepTimingKind.None, Minutes = minutes },
        Appliance = celsius > 0 ? Appliance.Oven : Appliance.Unspecified, Celsius = celsius,
    };

    private static RecipeStep Wait(string text, int minutes) => new() { Text = text, Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = minutes, WaitPlace = WaitPlace.Fridge } };

    private static Recipe Of(params RecipeStep[] steps)
    {
        var recipe = new Recipe { Id = "q", Title = "Quiche", Servings = 6 };
        recipe.Method.AddRange(steps);
        return recipe;
    }

    private static int Parts(Recipe recipe) => LongWait.Splits(recipe) ? recipe.Method.Count(s => s.Timing.Kind == StepTimingKind.LongWait) + 1 : 1;

    [Fact]
    public void A_wait_after_all_the_cooking_is_the_wait_for_the_day_its_eaten()
    {
        var baked = Of(Step("Fill the case.", 15), Step("Bake.", 40, 200), Wait("Overnight in the fridge.", 900), Step("Cut it up."));
        Assert.Equal(1, Parts(CookedAhead.Of(baked)));
        Assert.Equal(2, Parts(baked)); // the recipe itself is left as it is
    }

    [Fact]
    public void A_wait_with_cooking_still_to_come_stays()
    {
        var dough = Of(Step("Mix.", 10), Wait("In the fridge for 3 days.", 4320), Step("Bake.", 10, 250));
        Assert.Same(dough, CookedAhead.Of(dough));
        var both = CookedAhead.Of(Of(Step("Mix.", 10), Wait("In the fridge.", 4320), Step("Bake.", 10, 250), Wait("Overnight.", 900), Step("Slice.")));
        Assert.Equal(2, Parts(both));
        Assert.Equal(StepTimingKind.LongWait, both.Method[1].Timing.Kind);
        // No oven in it at all: the last step with a time is the last of the cooking.
        Assert.Equal(1, Parts(CookedAhead.Of(Of(Step("Simmer.", 30), Wait("Overnight.", 900), Step("Serve.")))));
    }

    private static readonly Guid Quiche = Guid.NewGuid(), Roast = Guid.NewGuid(), Slice = Guid.NewGuid();

    private static HeatWanted Wants(Guid meal, string dish, int celsius, DateTimeOffset from, DateTimeOffset to, bool ahead = true, Appliance appliance = Appliance.Oven) => new(meal, ahead, dish, appliance, celsius, from, to);

    [Fact]
    public void Two_heats_at_once_are_said_once_for_each_pair()
    {
        var clash = Assert.Single(CookedAhead.Clashes(
        [
            Wants(Quiche, "Zucchini Quiche", 200, At(16), At(16, 30)), Wants(Quiche, "Zucchini Quiche", 200, At(16, 30), At(17)),
            Wants(Roast, "Roast Lamb", 180, At(16, 15), At(17, 30), ahead: false),
        ]));
        Assert.Equal("Zucchini Quiche wants the oven at 200 °C and Roast Lamb wants it at 180 °C, both about 4:15 pm.", CookedAhead.Words(clash, Zone));
    }

    [Fact]
    public void Nothing_is_said_when_the_oven_does_for_both()
    {
        // The same heat, one after the other, the air fryer beside the oven, and two meals of the day itself (theirs is the day's own business).
        Assert.Empty(CookedAhead.Clashes([Wants(Quiche, "Quiche", 180, At(16), At(17)), Wants(Slice, "Slice", 180, At(16), At(17))]));
        Assert.Empty(CookedAhead.Clashes([Wants(Quiche, "Quiche", 200, At(16), At(17)), Wants(Slice, "Slice", 180, At(17), At(18))]));
        Assert.Empty(CookedAhead.Clashes([Wants(Quiche, "Quiche", 200, At(16), At(17)), Wants(Slice, "Slice", 180, At(16), At(17), appliance: Appliance.AirFryer)]));
        Assert.Empty(CookedAhead.Clashes([Wants(Quiche, "Quiche", 200, At(16), At(17), ahead: false), Wants(Slice, "Slice", 180, At(16), At(17), ahead: false)]));
    }
}
