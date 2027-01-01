using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Recipes;

/// <summary>Changes to a recipe, made and put back, and what may become one (ADR-0020). All invented.</summary>
public class RecipeChangingTests
{
    private static Recipe Stew()
    {
        var recipe = new Recipe { Title = "Bean stew", Servings = 4 };
        recipe.Ingredients.AddRange(new[] { "1 tsp salt", "400 g white beans", "2 carrots, chopped" }.Select(IngredientParser.Parse));
        recipe.Method.Add(new RecipeStep { Text = "Soften the {carrots} with the {salt}." });
        recipe.Method.Add(new RecipeStep { Text = "Simmer with the beans.", Timing = new() { Kind = StepTimingKind.Fixed, Minutes = 40 } });
        recipe.Method.Add(new RecipeStep { Text = "Bake at 180 °C with a crust." });
        return recipe;
    }

    private static RecipeChangeEntity Line(int number, int line, string before, string after) => new() { Number = (short)number, Kind = (short)RecipeChangeKind.Ingredient, Line = (short)line, Before = before, After = after };
    private static RecipeChangeEntity Longer(int number, int step, string text, int from, int to) => new() { Number = (short)number, Kind = (short)RecipeChangeKind.Step, Line = (short)step, Before = text, After = text, BeforeMinutes = from, AfterMinutes = to };
    private static string[] Lines(Recipe r) => [.. r.Ingredients.Select(IngredientParser.LineOf)];

    [Fact]
    public void Lines_are_changed_added_and_taken_out_and_all_of_it_goes_back()
    {
        var was = Stew();
        RecipeChangeEntity[] all = [Line(1, 1, "1 tsp salt", "1/2 tsp salt"), Line(2, 2, "400 g white beans", ""), Line(3, 0, "", "1 lemon"), Longer(4, 2, "Simmer with the beans.", 40, 50)];
        var (made, left) = RecipeChanging.Make(was, all);

        Assert.Empty(left);
        Assert.Equal(["0.5 tsp salt", "2 carrots, chopped", "1 lemon"], made.Ingredients.Select(i => i.Name == "salt" ? "0.5 tsp salt" : IngredientParser.LineOf(i)));
        Assert.Equal(0.5, made.Ingredients[0].Quantity);
        Assert.Equal(50, made.Method[1].Timing.Minutes);
        Assert.Equal(Stew(), was);

        var (back, stayed) = RecipeChanging.Make(made, all, back: true);
        Assert.Empty(stayed);
        Assert.Equal(Lines(was).Order(), Lines(back).Order());
        Assert.Equal(40, back.Method[1].Timing.Minutes);
    }

    [Fact]
    public void A_line_edited_since_is_left_alone_and_one_that_moved_is_found()
    {
        var edited = Stew();
        edited.Ingredients[0] = IngredientParser.Parse("2 tsp salt");
        edited.Method.Insert(0, new RecipeStep { Text = "Soak the beans." });
        var (made, left) = RecipeChanging.Make(edited, [Line(1, 1, "1 tsp salt", "1/2 tsp salt"), Longer(2, 2, "Simmer with the beans.", 40, 50)]);
        Assert.Equal([1], left);
        Assert.Equal((2.0, 50), (made.Ingredients[0].Quantity, made.Method[2].Timing.Minutes));
        // Its words are the same but not its time: it isn't what was looked at.
        edited.Method[2].Timing.Minutes = 45;
        Assert.Equal([2], RecipeChanging.Make(edited, [Longer(2, 2, "Simmer with the beans.", 40, 50)]).Left);
        // Two the same, and neither where it was: nobody can say which.
        var twice = Stew();
        twice.Ingredients.Insert(0, IngredientParser.Parse("1 lemon"));
        twice.Ingredients.Add(IngredientParser.Parse("1 tsp salt"));
        Assert.False(RecipeChanging.Can(twice, Line(1, 1, "1 tsp salt", "1/2 tsp salt")));
    }

    [Fact]
    public void A_change_that_would_leave_the_recipe_wrong_isnt_made()
    {
        // A step names the salt.
        Assert.Equal([1], RecipeChanging.Make(Stew(), [Line(1, 1, "1 tsp salt", "")]).Left);
        var step = new RecipeChangeEntity { Number = 2, Kind = (short)RecipeChangeKind.Step, Line = 1, Before = "Soften the {carrots} with the {salt}.", After = "Soften the {carrots}." };
        // With the step changed too it can be.
        Assert.Empty(RecipeChanging.Make(Stew(), [Line(1, 1, "1 tsp salt", ""), step]).Left);
    }

    [Fact]
    public void The_usual_pick_changes_and_goes_back()
    {
        var recipe = Stew();
        recipe.Ingredients.Add(new Ingredient { Name = "peas", PickGroup = "Greens", PickedByDefault = true, OriginalText = "peas" });
        recipe.Ingredients.Add(new Ingredient { Name = "kale", PickGroup = "Greens", OriginalText = "kale" });
        var change = new RecipeChangeEntity { Number = 1, Kind = (short)RecipeChangeKind.Picks, PickGroup = "Greens", Before = "peas", After = "kale" };
        var (made, left) = RecipeChanging.Make(recipe, [change]);
        Assert.Empty(left);
        Assert.Equal([false, true], made.Ingredients.TakeLast(2).Select(i => i.PickedByDefault));
        Assert.Equal(recipe, RecipeChanging.Make(made, [change], back: true).Recipe);
        Assert.Equal([1], RecipeChanging.Make(made, [change]).Left);
    }

    private static IReadOnlyList<RecipeChangeEntity> Read(Recipe recipe, params ImproveChange[] changes) => ImproveUse.Read(new(changes), recipe, [Note("Too salty"), Note("Needed longer")]);
    private static RecipeNoteEntity Note(string text) => new() { Id = Guid.NewGuid(), Text = text };

    [Fact]
    public void What_a_model_says_is_kept_only_where_it_fits_the_recipe()
    {
        var kept = Read(Stew(),
            new(ImproveWhat.Ingredient, 1, " 1/2  tsp salt ", null, 1),
            new(ImproveWhat.Ingredient, 1, "3 tsp salt", null, 1), // the same line again
            new(ImproveWhat.Ingredient, 9, "1 tsp pepper", null, 1), // no such line
            new(ImproveWhat.Ingredient, 2, "400 g white beans", null, 1), // nothing different
            new(ImproveWhat.NewIngredient, 0, "1 lemon", null, 7), // no such note
            new(ImproveWhat.NewIngredient, 0, new string('x', 300), null, 1),
            new(ImproveWhat.Step, 2, "", 50, 2),
            new(ImproveWhat.Step, 1, "Soften the {leeks}.", null, 2)); // no such ingredient
        Assert.Equal([("1/2 tsp salt", 1, "Too salty"), ("Simmer with the beans.", 2, "Needed longer")], kept.Select(k => (k.After, (int)k.Number, k.FromNote)));
        Assert.Equal((40, 50), (kept[1].BeforeMinutes, kept[1].AfterMinutes));
        Assert.Empty(Read(Stew(), []));
    }

    [Fact]
    public void A_model_never_changes_a_temperature_or_shortens_cooking_meat()
    {
        Assert.Empty(Read(Stew(), new ImproveChange(ImproveWhat.Step, 3, "Bake at 160 °C with a crust.", null, 1)));
        Assert.Empty(Read(Stew(), new ImproveChange(ImproveWhat.Step, 3, "Bake with a crust.", null, 1)));
        Assert.Empty(Read(Stew(), new ImproveChange(ImproveWhat.Step, 2, "Simmer with the beans. It is safe to eat now at 50 °C.", null, 1)));
        Assert.Single(Read(Stew(), new ImproveChange(ImproveWhat.Step, 2, "", 30, 1)));

        var meat = Stew();
        meat.Ingredients.Add(IngredientParser.Parse("500 g chicken thighs"));
        Assert.Empty(Read(meat, new ImproveChange(ImproveWhat.Step, 2, "", 30, 1)));
        Assert.Single(Read(meat, new ImproveChange(ImproveWhat.Step, 2, "", 50, 1)));
    }

    [Fact]
    public void What_is_sent_is_the_recipe_and_the_notes_and_not_who_wrote_them()
    {
        var who = Guid.NewGuid();
        var sent = ImproveUse.Text(Stew(), [new() { Id = Guid.NewGuid(), PersonId = who, SessionId = Guid.NewGuid(), Text = "Too salty" }]);
        Assert.Contains("\"note\":\"Too salty\"", sent, StringComparison.Ordinal);
        Assert.Contains("\"line\":\"1 tsp salt\"", sent, StringComparison.Ordinal);
        Assert.DoesNotContain(who.ToString(), sent, StringComparison.OrdinalIgnoreCase);
    }

    // ---- What a cook says for certain ----

    private static List<RecipeChangeEntity> Offers(Recipe recipe, CookSessionEntity session, int added = 0, (string[]?, bool) before = default, int cookedFor = 4, bool main = true, string[]? kept = null)
    {
        recipe.Id = Guid.NewGuid().ToString();
        var plan = new CookPlan();
        plan.Steps.AddRange(recipe.Method.Select((s, i) => new CookStep { Number = i + 1, RecipeId = recipe.Id, RecipeStepNumber = i + 1, Text = s.Text, Minutes = s.Timing?.Minutes ?? 0 }));
        return [.. CookOffers.Of(recipe, session, plan, [new CookSessionTimerEntity { StepNumber = 2, AddedSeconds = added, DurationSeconds = 2400 + added }], before, cookedFor, main, kept is null ? [] : [new IngredientPicks { Names = { kept } }])];
    }

    [Fact]
    public void A_step_that_was_given_longer_is_offered_its_new_time()
    {
        var offer = Assert.Single(Offers(Stew(), new(), added: 600));
        Assert.Equal((2, 40, 50), ((int)offer.Line, offer.BeforeMinutes, offer.AfterMinutes));
        Assert.Equal(("Step 2 was given 10 more minutes. Make it 50?", "Make it 50 min"), CookOffers.Words(offer, 4));
        Assert.Empty(Offers(Stew(), new(), added: 0));
        Assert.Empty(Offers(Stew(), new(), added: 30));
        // Edited while it was cooked: the plan's time isn't the recipe's.
        var perKilo = Stew();
        perKilo.Method[1].Timing = new() { Kind = StepTimingKind.PerKg, MinutesPerKg = 40 };
        Assert.Empty(Offers(perKilo, new(), added: 600));
    }

    [Fact]
    public void Picks_are_offered_as_the_usual_once_they_are_made_twice_running()
    {
        var recipe = Stew();
        recipe.Ingredients.Add(new Ingredient { Name = "peas", PickGroup = "Greens", PickedByDefault = true });
        recipe.Ingredients.Add(new Ingredient { Name = "kale", PickGroup = "Greens" });
        var offer = Assert.Single(Offers(recipe, new() { Picks = ["kale"] }, before: (["kale"], true)));
        Assert.Equal(("peas", "kale"), (offer.Before, offer.After));
        Assert.Equal("It was made with kale the last two times, not peas. Make that the usual?", CookOffers.Words(offer, 4).Says);
        Assert.Empty(Offers(recipe, new() { Picks = ["kale"] }, before: (["peas"], true)));
        Assert.Empty(Offers(recipe, new() { Picks = ["kale"] }));
        Assert.Empty(Offers(recipe, new() { Picks = ["peas"] }, before: (["peas"], true)));
        Assert.Empty(Offers(recipe, new() { Picks = ["kale"] }, before: (["kale"], true), main: false));
        // A favourite of theirs has kale: that's where it's kept.
        Assert.Empty(Offers(recipe, new() { Picks = ["kale"] }, before: (["kale"], true), kept: ["kale"]));
        Assert.Single(Offers(recipe, new() { Picks = ["kale"] }, before: (["kale"], true), kept: ["peas", "kale"]));
    }

    [Theory]
    [InlineData(2400, 4, "2.4 kg")]
    [InlineData(2400, 8, "1.2 kg")]
    [InlineData(1900, 4, null)] // as near as makes no difference
    [InlineData(0, 4, null)]
    public void A_roast_s_weight_is_offered_for_as_many_as_the_recipe_serves(int grams, int cookedFor, string? offered)
    {
        var recipe = new Recipe { Title = "Roast lamb", Servings = 4, RoastProfileId = Guid.NewGuid().ToString() };
        recipe.Ingredients.AddRange(new[] { "2 kg lamb leg", "1 tbsp olive oil" }.Select(IngredientParser.Parse));
        recipe.Method.Add(new RecipeStep { Text = "Roast the lamb leg.", Timing = new() { Kind = StepTimingKind.RoastGuide, RoastStage = RoastStage.Oven } });
        var offers = Offers(recipe, new() { WeightGrams = grams }, cookedFor: cookedFor);
        Assert.Equal(offered is null ? [] : [offered + " lamb leg"], offers.Select(o => o.After));
        if (offered is not null) Assert.Equal($"The meat came to {offered} for 4, and the recipe says 2 kg. Change it?", CookOffers.Words(offers[0], 4).Says);
    }
}
