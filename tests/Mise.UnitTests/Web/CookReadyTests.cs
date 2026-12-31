using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Web;
using static Mise.UnitTests.Web.CookSamples;

namespace Mise.UnitTests.Web;

/// <summary>"Get ready" for the next step (ADR-0014): only what the step or the plan already says.</summary>
public class CookReadyTests
{
    private static RecipeStep Step(string text, int minutes = 0, int celsius = 0, Appliance appliance = Appliance.Unspecified) => new()
    {
        Text = text, Timing = new StepTiming { Kind = minutes > 0 ? StepTimingKind.Fixed : StepTimingKind.None, Minutes = minutes },
        Appliance = celsius > 0 && appliance == Appliance.Unspecified ? Appliance.Oven : appliance, Celsius = celsius,
    };

    private static Recipe Of(string title, params RecipeStep[] steps)
    {
        var r = new Recipe { Id = title, Title = title, Servings = 4 };
        r.Method.AddRange(steps);
        return r;
    }

    private static CookPlanInput Input(Recipe recipe) => new(recipe, null, 4, 0, Doneness.Unspecified, At(18, 30), null, At(9, 0));

    private static IReadOnlyList<string> Ready(CookPlan plan, int step, DateTimeOffset now, params int[] ticked)
    {
        var session = new CookSession { Id = "s", Plan = plan, State = CookSessionState.Active };
        session.TickedIngredients.Add(ticked);
        var model = CookSessionModel.Create(session, FlowPeople(), CookView.Step, step, now, Zone);
        return [.. CookReady.For(model, plan.Steps[step]).Select(i => i.Text)];
    }

    [Fact]
    public void The_oven_says_when_to_turn_it_on_and_how_long_it_takes()
    {
        var plan = CookPlanner.Plan(Input(Of("Pie", Step("Roll the pastry.", 40), Step("Bake.", 30, 200))));
        var heat = plan.Heat[0];
        var on = heat.Time.ToDateTimeOffset();
        Assert.Equal([$"Turn the oven on to 200 °C at {CookPlanText.Clock(on, Zone)}: {heat.HeatMinutes} min to heat"], Ready(plan, 1, on.AddMinutes(-5)));
        Assert.Equal([$"Turn the oven on to 200 °C now, if it isn't on yet: {heat.HeatMinutes} min to heat"], Ready(plan, 1, on));
    }

    [Fact]
    public void An_oven_in_use_isnt_changed_before_the_step()
    {
        var plan = CookPlanner.Plan(Input(Of("Bread", Step("Bake it hot.", 15, 230), Step("Bake it lower.", 30, 190), Step("Bake on.", 5, 190))));
        Assert.Equal(["Turn the oven down to 190 °C when it starts"], Ready(plan, 1, At(17, 45)));
        Assert.Equal(["Uses the oven at 190 °C"], Ready(plan, 2, At(18, 0)));
    }

    [Fact]
    public void A_roast_goes_by_its_own_timeline()
    {
        Assert.Equal(["Turn the oven on to 220 °C now, if it isn't on yet: 20 min to heat"], Ready(RibEyePlan(), 3, At(16, 45)).Where(t => t.Contains("oven", StringComparison.Ordinal)));
    }

    [Fact]
    public void What_isnt_ticked_is_to_get_out()
    {
        var plan = BolognesePlan();
        Assert.Equal(["Get out 700 g passata; 1 tbsp tomato paste; 1 cup beef stock"], Ready(plan, 4, At(17, 30)));
        Assert.Equal(["Get out 1 tbsp tomato paste"], Ready(plan, 4, At(17, 30), 6, 8));
        Assert.Equal(["Its ingredients are ticked off"], Ready(plan, 4, At(17, 30), 6, 7, 8));
    }

    [Fact]
    public void Theres_nothing_to_get_ready_for_a_step_thats_done_or_days_away()
    {
        var plan = BolognesePlan();
        plan.Steps[4].DoneByPersonId = "ella";
        Assert.Empty(Ready(plan, 4, At(17, 30)));

        var far = BolognesePlan();
        far.Steps[4].Part = 2;
        Assert.Empty(Ready(far, 4, At(17, 30)));
    }

    [Fact]
    public void When_it_starts_or_was_to()
    {
        var plan = BolognesePlan();
        var step = plan.Steps[5];
        var at = step.StartTime.ToDateTimeOffset();
        Assert.Equal($"Starts {CookPlanText.Clock(at, Zone)}", CookReady.When(plan, step, at.AddMinutes(-1), Zone));
        Assert.Equal($"Planned for {CookPlanText.Clock(at, Zone)}", CookReady.When(plan, step, at.AddMinutes(1), Zone));
    }
}
