using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Web;
using static Mise.UnitTests.Web.CookSamples;

namespace Mise.UnitTests.Web;

/// <summary>The time strip (ADR-0014): the whole cook to scale, or the part under way.</summary>
public class CookStripTests
{
    private static RecipeStep Step(string text, int minutes = 0) =>
        new() { Text = text, Timing = new StepTiming { Kind = minutes > 0 ? StepTimingKind.Fixed : StepTimingKind.None, Minutes = minutes } };

    private static Recipe Of(string title, params RecipeStep[] steps)
    {
        var r = new Recipe { Id = title, Title = title, Servings = 4 };
        r.Method.AddRange(steps);
        return r;
    }

    private static CookPlanInput Input(Recipe recipe, RoastProfile? profile = null, int grams = 0) => new(recipe, profile, 4, grams, Doneness.Unspecified, At(18, 30), null, At(9, 0));

    private static CookSession Session(CookPlan plan) => new() { Id = "s", Plan = plan };

    [Fact]
    public void A_timed_step_is_as_long_as_its_minutes_and_ends_when_it_ends()
    {
        // An hour and forty: 60, then 40 minutes.
        var strip = CookStrip.For(Session(CookPlanner.Plan(Input(Of("Stew", Step("Brown it.", 60), Step("Simmer.", 40))))))!;
        Assert.Equal((At(16, 50), At(18, 30), true), (strip.From, strip.To, strip.Eats));
        Assert.Equal([(0d, 60d), (60d, 40d)], Assert.Single(strip.Lanes).Blocks.Select(b => (Math.Round(b.Left, 2), Math.Round(b.Width, 2))));
        Assert.Equal(50, strip.At(At(17, 40)), 2);
        Assert.Equal((0, 100), (strip.At(At(12, 0)), strip.At(At(20, 0))));
    }

    [Fact]
    public void Steps_with_no_time_share_the_gap_and_one_with_no_gap_is_still_wide_enough_to_press()
    {
        // As CookSamples: 5:10 pm to 6:30 pm, the first two before the 5:19 pm one, 5 between 4 and 6, and 8 and 9 at the serve time.
        var blocks = Assert.Single(CookStrip.For(Session(BolognesePlan()))!.Lanes).Blocks;
        Assert.Equal(blocks[0].Width, blocks[1].Width, 6);
        Assert.All(blocks, b => Assert.InRange(b.Width, CookStrip.Narrowest - 0.001, 100));
        Assert.Equal(100, blocks[^1].Left + blocks[^1].Width, 6);
        Assert.All(blocks.Zip(blocks.Skip(1)), p => Assert.True(p.First.Left + p.First.Width <= p.Second.Left + 0.001));
    }

    [Fact]
    public void Any_number_of_steps_fit()
    {
        var recipe = Of("Long", [.. Enumerable.Range(1, 40).Select(n => Step($"Step {n}.")), Step("Bake.", 30)]);
        var blocks = CookStrip.For(Session(CookPlanner.Plan(Input(recipe))))!.Lanes.Single().Blocks;
        Assert.Equal(41, blocks.Count);
        Assert.All(blocks, b => Assert.True(b.Left >= 0 && b.Width > 0 && b.Left + b.Width <= 100.001));
    }

    [Fact]
    public void Steps_that_go_on_at_once_have_a_line_each()
    {
        // The potatoes go in beside the beef.
        var lane = Assert.Single(CookStrip.For(Session(RibEyePlan()))!.Lanes);
        Assert.Equal(2, lane.Rows);
        Assert.Equal((0, 1), (lane.Blocks[3].Row, lane.Blocks[4].Row));
    }

    [Fact]
    public void Each_dish_has_its_own_line_and_name_in_the_meals_order()
    {
        var plan = CookPlanner.Together(Input(Of("Curry", Step("Simmer.", 40))), [Input(Of("Rice", Step("Boil.", 60)))]);
        var strip = CookStrip.For(Session(plan))!;
        Assert.Equal(["Curry", "Rice"], strip.Lanes.Select(l => l.Dish));
        Assert.Equal(2, strip.Rows);
        Assert.Equal(33.33, strip.Lanes[0].Blocks[0].Left, 2);
    }

    [Fact]
    public void Over_several_days_its_the_part_under_way()
    {
        var recipe = Of("Pizza", Step("Mix the dough.", 30),
            new RecipeStep { Text = "Into the fridge.", Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = 1440, ShortestMinutes = 1440, LongestMinutes = 1440 } },
            Step("Shape it.", 20), Step("Bake.", 10));
        var plan = CookPlanner.Plan(Input(recipe) with { Now = At(9, 0, 18), Days = new OverDays { Zone = Zone, EarlyAt = new(18, 0), EatAt = new(18, 30) } });
        var first = CookStrip.For(Session(plan))!;
        Assert.Equal([1, 2], first.Lanes.Single().Blocks.Select(b => b.Step.Number));
        Assert.Equal((false, plan.Parts[0].EndTime.ToDateTimeOffset()), (first.Eats, first.To));

        plan.Steps[0].DoneByPersonId = plan.Steps[1].DoneByPersonId = "mum";
        var last = CookStrip.For(Session(plan))!;
        Assert.Equal([3, 4], last.Lanes.Single().Blocks.Select(b => b.Step.Number));
        Assert.Equal((true, At(18, 0), At(18, 30)), (last.Eats, last.From, last.To));
    }

    [Fact]
    public void A_cook_that_takes_no_time_has_no_strip()
    {
        Assert.Null(CookStrip.For(Session(CookPlanner.Plan(Input(Of("Toast", Step("Toast it.")))))));
        Assert.Null(CookStrip.For(Session(CookPlanner.Plan(Input(Of("Nothing"))))));
        Assert.Null(CookStrip.For(new CookSession()));
    }
}
