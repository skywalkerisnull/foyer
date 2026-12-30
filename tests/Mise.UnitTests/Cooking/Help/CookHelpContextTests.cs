using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Cooking.Help;
using Mise.UnitTests.Web;

namespace Mise.UnitTests.Cooking.Help;

/// <summary>What goes with a question, and what's shown of an answer.</summary>
public class CookHelpContextTests
{
    private static readonly DateTimeOffset Now = CookSamples.At(17, 30);

    private static CookSession Cooking(Recipe recipe, int servings = 4)
    {
        var session = new CookSession { Id = "s1", RecipeId = recipe.Id, Servings = servings, Title = recipe.Title, Plan = CookPlanner.Plan(new(recipe, null, servings, 0, Doneness.Unspecified, null, Now.AddMinutes(-30), Now, null)) };
        var done = session.Plan.Steps[0];
        (done.DoneByPersonId, done.DoneTime) = ("ella", Timestamp.FromDateTimeOffset(Now.AddMinutes(-22)));
        session.TickedIngredients.Add(0);
        session.Cooks.Add(new SessionCook { PersonId = "ella" });
        session.Note = "the finish note";
        session.Timers.Add(new CookTimer { Id = "t1", StepNumber = 3, Label = "Step 3", DurationSeconds = 480, State = CookTimerState.Running, EndTime = Timestamp.FromDateTimeOffset(Now.AddMinutes(3)), StartedByPersonId = "ella" });
        session.Timers.Add(new CookTimer { Id = "t2", Label = "Ring Nan at 6", DurationSeconds = 480, State = CookTimerState.Running, EndTime = Timestamp.FromDateTimeOffset(Now.AddMinutes(3)) });
        return session;
    }

    private static CookHelpContext About(CookSession session, Recipe recipe, int step = 3, string question = "Does this look right?", bool photo = true, params string[] allergies) =>
        CookHelpContext.Of(session, step, recipe, null, allergies, question, photo, [], Now);

    [Fact]
    public void It_says_where_the_cook_is_up_to_and_nothing_of_who_or_when()
    {
        var recipe = CookSamples.Bolognese();
        (recipe.Description, recipe.SourceUrl) = ("Nan's.\nRose likes it mild.", "https://example.com/bolognese");
        var about = About(Cooking(recipe, 8), recipe, allergies: ["Peanuts", "peanut", "Eggs"]);
        var said = JsonNode.Parse(about.Text)!;

        Assert.Equal("Does this look right?", said["question"]!.GetValue<string>());
        Assert.Equal("attached", said["photo"]!.GetValue<string>());
        Assert.Equal(["someone eating has an egg allergy", "someone eating has a peanut allergy"], said["allergies"]!.AsArray().Select(a => a!.GetValue<string>()));
        var its = said["recipe"]!;
        Assert.Equal(("Spaghetti bolognese", "Nan's. Rose likes it mild.", 8), (its["title"]!.GetValue<string>(), its["notes"]!.GetValue<string>(), its["servings"]!.GetValue<int>()));
        Assert.Equal(("1 kg beef mince", true), (its["ingredients"]![0]!["what"]!.GetValue<string>(), its["ingredients"]![0]!["ticked"]!.GetValue<bool>()));
        Assert.False(its["ingredients"]![1]!["ticked"]!.GetValue<bool>());
        var steps = its["steps"]!.AsArray();
        Assert.Equal(9, steps.Count);
        Assert.Equal("22 minutes ago", steps[0]!["done"]!.GetValue<string>());
        Assert.Equal(3, Assert.Single(steps, s => s!["they_are_here"] is not null)!["number"]!.GetValue<int>());
        var timer = Assert.Single(said["timers"]!.AsArray())!;
        Assert.Equal((3, "8 minutes", "5 minutes"), (timer["step"]!.GetValue<int>(), timer["set_for"]!.GetValue<string>(), timer["has_run"]!.GetValue<string>()));

        foreach (var never in new[] { "ella", "Ring Nan", "finish note", "example.com", "2026", "17:", "s1", "t1", "r1" }) Assert.DoesNotContain(never, about.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("beef", about.Risky?.Name);
    }

    [Fact]
    public void Cooking_several_dishes_only_the_one_theyre_on_goes()
    {
        var (main, side) = (CookSamples.Bolognese(), new Recipe { Id = "r2", Title = "Garlic bread", Servings = 4 });
        side.Ingredients.Add(new Ingredient { Name = "baguette", Quantity = 1 });
        side.Method.Add(new RecipeStep { Text = "Bake the baguette.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 12 } });
        var input = new CookPlanInput(main, null, 4, 0, Doneness.Unspecified, Now.AddHours(1), null, Now, null);
        var session = new CookSession { Id = "s1", RecipeId = "r1", Servings = 4, Plan = CookPlanner.Together(input, [input with { Recipe = side }]) };
        var bread = session.Plan.Steps.First(s => s.Dish == "Garlic bread");

        var about = About(session, side, bread.Number);
        Assert.Contains("baguette", about.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("mince", about.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Spaghetti", about.Text, StringComparison.Ordinal);
        Assert.Null(about.Risky);
        var other = About(session, main, session.Plan.Steps.First(s => s.Dish != "Garlic bread").Number);
        Assert.DoesNotContain("baguette", other.Text, StringComparison.Ordinal);
    }

    private static HelpSaid Said(string verdict = "Too wet, easy to fix", string why = "It should hold a ball by now.", string[]? steps = null, bool safe = false, TimerSaid? timer = null, string? note = null) =>
        new(verdict, why, steps ?? ["Add a little flour."], HowSure.FairlySure, "", safe, timer, note, ["Is it kneaded enough?"]);

    private static CookHelpContext Dough()
    {
        var recipe = new Recipe { Id = "d", Title = "Pizza dough", Servings = 4 };
        recipe.Method.Add(new RecipeStep { Text = "Mix with water at 38°C.", Timing = new StepTiming { Kind = StepTimingKind.None } });
        return About(Cooking(recipe), recipe, 1);
    }

    [Fact]
    public void An_answer_is_shown_with_its_suggestions_and_tidied()
    {
        var (answer, drafts) = CookHelpAnswer.From(Said(why: "It's wet — add flour.\nThen mix.", timer: new("Mix in the flour", 3), note: "needed ½ cup more flour"), Dough(), true);
        Assert.Equal(("Too wet, easy to fix", "It's wet, add flour. Then mix.", CookSureness.FairlySure, "A photo can't show how it feels.", "", false), (answer.Verdict, answer.Why, answer.Sureness, answer.Unsure, answer.Safety, answer.FromFoyer));
        Assert.Equal([new(CookDraftKind.Timer, "Mix in the flour", 3), new(CookDraftKind.RecipeNote, "needed ½ cup more flour", 0)], drafts);
        // A timer nobody could set isn't suggested.
        Assert.Empty(CookHelpAnswer.From(Said(timer: new("Forever", 100_000)), Dough(), true).Drafts);
        Assert.Equal(CookHelpAnswer.MostLabel, Assert.Single(CookHelpAnswer.From(Said(timer: new(new string('x', 100), 3)), Dough(), true).Drafts).Text.Length);
    }

    [Fact]
    public void A_temperature_nobody_gave_it_is_left_out()
    {
        var (answer, _) = CookHelpAnswer.From(Said(why: "Water at 38°C is right. Prove it at 27°C.", steps: ["Heat the oven to 250°C.", "Knead it."]), Dough(), true);
        Assert.Equal("Water at 38°C is right.", answer.Why);
        Assert.Equal(["Knead it."], answer.Steps);
    }

    [Theory]
    [InlineData("Cooked through", "Golden all over.", false)]
    [InlineData("On track", "It's safe to eat.", false)]
    [InlineData("On track", "Take it to 63°C.", false)]
    [InlineData("On track", "Golden all over.", true)]
    public void Foyers_own_answer_takes_the_place_of_one_that_goes_too_far(string verdict, string why, bool saysSo)
    {
        var recipe = new Recipe { Id = "c", Title = "Chicken schnitzel", Servings = 4 };
        recipe.Method.Add(new RecipeStep { Text = "Fry until golden.", Timing = new StepTiming { Kind = StepTimingKind.None } });
        var (answer, drafts) = CookHelpAnswer.From(Said(verdict, why, safe: saysSo), About(Cooking(recipe), recipe, 1), true);
        Assert.True(answer.FromFoyer);
        Assert.Equal("A photo can't tell you", answer.Verdict);
        Assert.Contains("75°C (Food Safety Information Council)", answer.Why, StringComparison.Ordinal);
        Assert.Equal([new(CookDraftKind.Timer, "Check the chicken", 5)], drafts);
        // And beside one that doesn't, there's a line about a thermometer all the same.
        Assert.Contains("thermometer", CookHelpAnswer.From(Said("Browning well", "Turn it over."), About(Cooking(recipe), recipe, 1), true).Answer.Safety, StringComparison.Ordinal);
    }
}
