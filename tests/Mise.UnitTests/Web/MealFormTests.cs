using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;
using Mise.Server;
using Mise.Server.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Mise.UnitTests.Web;

/// <summary>The pages that plan a meal made of parts, and put one together (ADR-0017).</summary>
public class MealFormTests
{
    private static Ingredient Line(string text, string recipe = "", bool make = false) =>
        IngredientParser.Parse(text) is var l && recipe.Length > 0 ? With(l, new MealLine { RecipeId = recipe, Make = make }) : l;

    private static Ingredient With(Ingredient line, MealLine meal)
    {
        line.Meal = meal;
        return line;
    }

    private static SavedMealPart Part(MealPartKind kind, bool many, bool shared, params SavedMealChoice[] choices) => new() { Kind = kind, PickMany = many, Shared = shared, Choices = { choices } };
    private static SavedMealChoice One(Ingredient line, bool usual = false, bool canBuy = false) => new() { Line = line, Usual = usual, CanBuy = canBuy };

    private static SavedMeal Pizza()
    {
        var garnish = Line("6 basil leaves");
        garnish.Meal = new MealLine { Part = MealPartKind.Garnish };
        return SavedMealReader.Finish(new SavedMeal
        {
            Id = "p", Name = "Pizza", Several = new MealSeveral { Count = 6, Sized = true, SizeMm = 229, WrittenMm = 229 },
            Parts =
            {
                Part(MealPartKind.Base, false, true, One(Line("dough", "dough", true), true)),
                Part(MealPartKind.Sauce, false, false, One(Line("60 g tomato sauce"), true), One(Line("30 g pesto", "pesto", true), canBuy: true)),
                Part(MealPartKind.Topping, true, false, One(Line("80 g mozzarella"), true), One(Line("40 g ham")), One(Line("30 g mushrooms"))),
                Part(MealPartKind.Garnish, true, false, One(Line("6 basil leaves"))),
            },
            Kinds = { new SavedPizza { Name = "House pizza", WrittenMm = 229, Toppings = { Line("80 g mozzarella"), Line("20 g ham"), garnish } } },
        }, new Dictionary<MealPartKind, string>());
    }

    private static readonly Dictionary<string, string> Recipes = new() { ["caramel onions"] = "onions" };

    private static void Do(MealForm form, SavedMeal meal, string command)
    {
        form.Command = command;
        Assert.True(form.Apply(meal, Recipes, 5, 4));
    }

    private static string On(MealKindRow row) => string.Join(", ", row.Lines.Select(l => $"{l.Quantity:0.##} {l.Name}"));

    [Fact]
    public void A_favourite_replaces_everything_thats_ticked()
    {
        var meal = SavedMealReader.Finish(new SavedMeal
        {
            Id = "r", Name = "Roast",
            Parts = { Part(MealPartKind.Main, false, true, One(Line("beef", "beef", true), true), One(Line("lamb", "lamb", true))), Part(MealPartKind.Sauce, true, true, One(Line("50 ml gravy"), true), One(Line("1 tsp mustard"))) },
            Kinds = { new SavedPizza { Name = "Lamb and mustard", Toppings = { With(Line("lamb"), new MealLine { RecipeId = "lamb", Make = true, Part = MealPartKind.Main }), With(Line("1 tsp mustard"), new MealLine { Part = MealPartKind.Sauce }) } } },
        }, new Dictionary<MealPartKind, string>());
        var form = new MealForm { Pick = [.. meal.Parts.Select(p => MealPick.Pack(ChosenMeals.Line(p, p.Choices[0])))] };
        Assert.Equal("beef, gravy", string.Join(", ", form.Lines.Select(l => l.Name)));
        Do(form, meal, MealForm.Ready + PizzaRules.Key("Lamb and mustard"));
        Assert.Equal("lamb, mustard", string.Join(", ", form.Lines.Select(l => l.Name)));
        Assert.Empty(form.Kinds);
        Assert.True(ChosenMeals.SameLines(meal.Kinds[0].Toppings, [.. form.Lines]));
    }

    [Fact]
    public void A_favourite_says_how_its_recipes_are_made_and_the_rest_are_as_usual()
    {
        static Ingredient Veg(string name, bool usual) => new() { Name = name, PickGroup = "Vegetables", PickedByDefault = usual };
        Recipe[] recipes = [new() { Id = "veg", Ingredients = { Veg("pumpkin", true), Veg("beetroot", false) } }, new() { Id = "lamb" }];
        Ingredient Made(string id, MealPartKind part) => With(Line(id), new MealLine { RecipeId = id, Make = true, Part = part });
        SavedPizza Kind(string name, params FavouriteRecipe[] made) => new() { Name = name, Toppings = { Made("lamb", MealPartKind.Main), Made("veg", MealPartKind.Side) }, Made = { made } };
        var meal = SavedMealReader.Finish(new SavedMeal
        {
            Id = "r", Name = "Roast", Parts = { Part(MealPartKind.Main, false, true, One(Line("lamb", "lamb", true), true)), Part(MealPartKind.Side, true, true, One(Line("veg", "veg", true), true)) },
            Kinds = { Kind("Ours", new FavouriteRecipe { RecipeId = "veg", Picks = new IngredientPicks { Names = { "beetroot" } } }, new FavouriteRecipe { RecipeId = "lamb", Doneness = Doneness.Medium }), Kind("Plain") },
        }, new Dictionary<MealPartKind, string>());
        var form = new MealForm();
        Do(form, meal, MealForm.Ready + PizzaRules.Key("Ours"));
        Assert.Equal(("beetroot", Doneness.Medium), (string.Join(", ", form.PicksOf("veg")!.Names), form.DonenessOf("lamb")));
        Assert.Equal((true, false), (form.Is(meal.Kinds[0], recipes), form.Is(meal.Kinds[1], recipes)));
        // As the page posts it: what was said of each recipe there.
        form.MadePosted = ["veg", "lamb"];
        Assert.Equal(meal.Kinds[0].Made.OrderBy(m => m.RecipeId), form.ToKeep(form.Lines, recipes).OrderBy(m => m.RecipeId));

        // One kept with nothing said of them is as usual, whatever was picked before.
        Do(form, meal, MealForm.Ready + PizzaRules.Key("Plain"));
        Assert.Equal((null, Doneness.Unspecified), (form.PicksOf("veg"), form.DonenessOf("lamb")));
        Assert.Equal((false, true), (form.Is(meal.Kinds[0], recipes), form.Is(meal.Kinds[1], recipes)));
        form.MadePosted = ["veg", "lamb"];
        form.MadePick = ["veg:pumpkin"];
        Assert.Empty(form.ToKeep(form.Lines, recipes));
        // In a meal planned medium, as usual has to be said.
        Assert.Equal(new MadeRecipe { RecipeId = "lamb", UsualDoneness = true }, Assert.Single(form.Made(recipes, [new MealEntry { RecipeId = "lamb", Doneness = Doneness.Medium }, new MealEntry { RecipeId = "veg" }])));
    }

    [Fact]
    public void Nothing_is_said_of_whats_from_the_freezer()
    {
        var form = new MealForm { Pick = [MealPick.Pack(With(Line("lamb"), new MealLine { RecipeId = "lamb", FreezerBatchId = "b1" }))], MadePosted = ["lamb"], MadeDone = ["lamb:Medium"] };
        Assert.Empty(form.Made([new Recipe { Id = "lamb" }], []));
    }

    [Theory]
    [InlineData("beetroot", "Vegetables", "beetroot")]
    [InlineData("", "Vegetables", "")]
    [InlineData("turnips", "Vegetables", "pumpkin")]
    [InlineData("turnips,beetroot", "Vegetables", "beetroot")]
    [InlineData("turnips", "Roots", "pumpkin")]
    [InlineData("", "", "pumpkin")]
    public void Picks_that_have_gone_are_as_usual(string picked, string groups, string now)
    {
        Ingredient[] lines = [new() { Name = "pumpkin", PickGroup = "Vegetables", PickedByDefault = true }, new() { Name = "beetroot", PickGroup = "Vegetables" }, new() { Name = "salt" }];
        Assert.Equal(now, string.Join(",", IngredientPicking.Kept(lines, picked.Split(',', StringSplitOptions.RemoveEmptyEntries), groups.Split(',', StringSplitOptions.RemoveEmptyEntries))!.Names));
        Assert.Null(IngredientPicking.Kept([lines[2]], ["beetroot"], ["Vegetables"]));
    }

    [Fact]
    public void Whats_from_the_freezer_this_time_is_made_when_its_kept()
    {
        var line = With(Line("lamb"), new MealLine { RecipeId = "lamb", FreezerBatchId = "b1" });
        var fresh = MealForm.Fresh(line);
        Assert.Equal(("", true, "b1"), (fresh.Meal.FreezerBatchId, fresh.Meal.Make, line.Meal.FreezerBatchId));
        Assert.Same(fresh, MealForm.Fresh(fresh));
    }

    [Fact]
    public void A_ready_made_kind_then_add_and_take_off()
    {
        var meal = Pizza();
        var form = new MealForm { Total = 2 };
        Do(form, meal, MealForm.Ready + PizzaRules.Key("House pizza"));
        Do(form, meal, MealForm.Ready + PizzaRules.Key("House pizza"));
        var card = Assert.Single(form.Kinds);
        Assert.Equal((2, "All 2 chosen", "80 mozzarella, 20 ham, 6 basil leaves"), (card.Count, form.ChosenText, On(card)));

        // Its own amount of ham is the usual here, not the choice's.
        var ham = card.Lines.Single(l => l.Name == "ham");
        Assert.Equal(MealForm.Usual, form.HowMuch(ham, meal, 0));
        Do(form, meal, $"do:0:{MealPick.Id(ham)}:little");
        Assert.Equal("80 mozzarella, 10 ham, 6 basil leaves", On(card));
        Assert.Equal(MealForm.Little, form.HowMuch(card.Lines.Single(l => l.Name == "ham"), meal, 0));
        Do(form, meal, $"do:0:{MealPick.Id(ham)}:off");
        Assert.Equal("80 mozzarella, 6 basil leaves", On(card));

        var chosen = form.ToChosen(meal, 229).Several;
        Assert.Equal((229, 2, "House pizza"), (chosen.SizeMm, chosen.Pizzas[0].Count, chosen.Pizzas[0].Name));
        Assert.Equal(MealPartKind.Garnish, chosen.Pizzas[0].Toppings[1].Meal.Part);
    }

    [Theory]
    [InlineData("mushroom", "30 mushrooms")]
    [InlineData("45 g mushrooms", "45 mushrooms")]
    [InlineData("20 g capers", "20 capers")]
    public void Something_typed_is_the_choice_it_names_or_just_itself(string typed, string expected)
    {
        var meal = Pizza();
        var form = new MealForm { Kinds = [new MealKindRow { Name = "Mine", WrittenMm = 229, New = typed, NewPart = 1 }] };
        Do(form, meal, MealForm.TakeNew + "0");
        Assert.Equal(expected, On(form.Kinds[0]));
        Assert.Null(form.Kinds[0].New);
        Assert.Equal(0, form.Open);
    }

    [Fact]
    public void A_recipe_typed_is_made_and_one_sauce_takes_the_others_place()
    {
        var meal = Pizza();
        var form = new MealForm { Kinds = [new MealKindRow { WrittenMm = 229, New = "Caramel onions", NewPart = 1 }] };
        Do(form, meal, MealForm.TakeNew + "0");
        Assert.Equal(("onions", true), (form.Kinds[0].Lines[0].Meal.RecipeId, form.Kinds[0].Lines[0].Meal.Make));
        foreach (var sauce in new[] { "tomato sauce", "pesto" })
        {
            (form.Kinds[0].New, form.Kinds[0].NewPart) = (sauce, 0);
            Do(form, meal, MealForm.TakeNew + "0");
        }

        Assert.Equal(["Caramel onions", "pesto"], form.Kinds[0].Lines.Select(l => l.Name));
        var pesto = form.Kinds[0].Lines[1];
        Do(form, meal, $"do:0:{MealPick.Id(pesto)}:buy");
        Assert.False(form.Kinds[0].Lines[1].Meal.Make);
        Assert.Equal("Pizza 1", MealForm.NameOf(form.Kinds[0], 0, meal));
    }

    [Fact]
    public void What_you_have_is_offered_first_and_what_was_added_last()
    {
        var part = Pizza().Parts[2];
        var extra = Line("20 g capers");
        extra.Meal = new MealLine { Part = MealPartKind.Topping };
        var offered = MealForm.Offer(part, [extra], l => l.Name == "mushrooms");
        Assert.Equal(["mushrooms", "mozzarella", "ham", "capers"], offered.Select(o => o.Line.Name));
        // For a bigger one than it's written for, by area.
        Assert.Equal(60, MealForm.Offer(part, [], _ => false, 1.5).Single(o => o.Line.Name == "ham").Line.Quantity);
    }

    [Fact]
    public void Lines_travel_whole_and_rubbish_is_dropped()
    {
        var line = Line("30 g pesto", "pesto", true);
        Assert.Equal(line, MealPick.Unpack(MealPick.Pack(line)));
        foreach (var bad in new[] { null, "", "%%%", "AAAA" }) Assert.Null(MealPick.Unpack(bad));
        var form = new MealForm { Command = "do:7:nothere:off" };
        Assert.True(form.Apply(Pizza(), Recipes, 5, 4));
    }

    [Fact]
    public void A_meal_is_put_together_and_read_back_the_same()
    {
        var meal = Pizza();
        var form = MealPartsForm.From(meal, inches: false);
        Assert.Equal((MealPartsForm.Sized, "22.9"), (form.Makes, form.Size == "23" ? "22.9" : form.Size));
        var back = form.ToMeal("p", 229);
        Assert.Equal(meal.Parts.Select(p => (p.Kind, p.PickMany, p.Shared, string.Join(",", p.Choices.Select(c => $"{c.Line.Name}{c.Line.Quantity}{c.Usual}{c.CanBuy}{c.Line.Meal?.RecipeId}")))),
            back.Parts.Select(p => (p.Kind, p.PickMany, p.Shared, string.Join(",", p.Choices.Select(c => $"{c.Line.Name}{c.Line.Quantity}{c.Usual}{c.CanBuy}{c.Line.Meal?.RecipeId}")))));

        (form.NewKind, form.Command) = ((int)MealPartKind.Side, MealPartsForm.AddPart);
        Assert.True(form.Apply(new Dictionary<string, string>()));
        (form.Parts[^1].New, form.Command) = ("50 g rocket\n1 handful olives", MealPartsForm.AddTo + "4");
        Assert.True(form.Apply(new Dictionary<string, string>()));
        Assert.Equal([true, false], form.Parts[4].Choices.Select(c => c.Usual));
        form.Command = MealPartsForm.Up + "4";
        form.Apply(new Dictionary<string, string>());
        Assert.Equal((int)MealPartKind.Side, form.Parts[3].Kind);
        form.Command = MealPartsForm.Out + "3.0";
        form.Apply(new Dictionary<string, string>());
        Assert.Single(form.Parts[3].Choices);
        form.Command = null;
        Assert.False(form.Apply(new Dictionary<string, string>()));
    }

    [Fact]
    public void A_dough_says_when_to_start_it()
    {
        var day = new DateOnly(2027, 1, 30);
        var dough = new Recipe { Title = "Slow dough", Method = { new RecipeStep { Text = "Rest.", Timing = new StepTiming { Kind = StepTimingKind.LongWait, WaitMinutes = 4320, ShortestMinutes = 2880, LongestMinutes = 5760 } } } };
        Assert.Equal("Slow dough: start it on Wednesday. It's on the plan that day, and you're reminded.", MealChoiceText.StartBy(dough, day, day.AddDays(-10))!.Value.Text);
        Assert.Equal(("Slow dough is best started on Wednesday, but today still works.", false), MealChoiceText.StartBy(dough, day, day.AddDays(-2)));
        Assert.True(MealChoiceText.StartBy(dough, day, day)!.Value.Late);
        Assert.Null(MealChoiceText.StartBy(new Recipe(), day, day));
    }

    /// <summary>"Pizza" finds the meal above its dough; a home can have whatever matches best first instead.</summary>
    [Theory]
    [InlineData("first", "Meals,Recipes")]
    [InlineData("mixed", "Recipes,Meals")]
    [Setting("mise.meals_first")]
    public async Task Meals_go_above_recipes_or_by_how_well_they_match(string choice, string expected)
    {
        var settings = new Chosen().With(MiseSettings.MealsFirst, choice);
        var results = await Ui.UiRenderer.RenderAsync<Mise.Server.Web.Components.Partials.RecipeResults>(new Dictionary<string, object?>
        {
            ["Recipes"] = new[] { new Recipe { Id = "r", Title = "Mozzarella sticks" } }, ["Query"] = "mozzarella", ["Saved"] = new[] { Pizza() },
        }, s => s.AddSingleton<ISettings>(settings));
        // And the same on the desktop shelf.
        var shelf = Shelf.Build("mozzarella", new(2026, 12, 19), [], [], [], [], [], [new Recipe { Id = "r", Title = "Mozzarella sticks" }], new PlanWays { MealsFirst = choice == "first" }, [Pizza()]);
        Assert.Equal(expected, string.Join(",", shelf.SearchResults.Select(r => r.Opens is "/mise/plan/meal/p" ? "Meals" : "Recipes")));
        var order = results.QuerySelectorAll(".row__title").Select(t => t.TextContent.Trim() == "Pizza" ? "Meals" : "Recipes");
        Assert.Equal(expected, string.Join(",", order));
    }

    [Fact]
    public void A_search_puts_meals_first_or_among_recipes()
    {
        var meals = AddMealChoices.Saved([Pizza()], "mozzarella", [], m => "/open/" + m.Id);
        Assert.Equal(("/open/p", 5), (Assert.Single(meals).Opens, meals[0].Rank));
        Assert.Empty(AddMealChoices.Saved([Pizza()], "beetroot", [], m => "/open/" + m.Id));
        var model = new AddMealModel("2026-12-19", null, MealSlot.Dinner, MealKind.Recipe, "mozzarella", null, [], [], null, null, null, null);
        Assert.Equal(["Mozzarella sticks", "Pizza", "Lasagne"], model.Mixed(meals, [new AddChoice("r:1", "Mozzarella sticks", ""), new AddChoice("r:2", "Lasagne", "")]).Select(c => c.Title));
    }
}
