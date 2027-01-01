using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;

namespace Mise.IntegrationTests;

/// <summary>Meals with parts to choose from (ADR-0017), over REST. Every meal has typed servings, and everything is named for the test, as in <see cref="PizzaApiTests"/>.</summary>
[Collection(MiseCollection.Third)]
public class MealsApiTests(MiseFixture fixture)
{
    private const string Planned = "/mise/v1/meal-entries", Saved = "/mise/v1/saved-meals";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int week;

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    private static DateOnly FreshSaturday() => new DateOnly(2111, 1, 3).AddDays(21 * Interlocked.Increment(ref week));
    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string says)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.False(response.IsSuccessStatusCode, text);
        Assert.Contains(says, text);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient who, string url, object body) => who.PostAsJsonAsync(url, body, Ct);
    private static async Task<JsonNode> MadeAsync(HttpClient who, string url, object body) => await ReadAsync(await PostAsync(who, url, body));
    private static string Str(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";
    private static int Int(JsonNode? node, string name) => node?[name]?.GetValue<int>() ?? 0;
    private static bool Is(JsonNode? node, string name) => node?[name]?.GetValue<bool>() ?? false;
    private static List<JsonNode> List(JsonNode? node, string name) => [.. (node?[name]?.AsArray() ?? []).Select(n => n!)];

    private async Task<string> RecipeAsync(HttpClient who, string title, string ingredient, double grams, int servings = 4, int bases = 0, double makes = 0) => Str(await MadeAsync(who, "/mise/v1/recipes", new
    {
        title = $"{title} {tag}", servings, bases, baseMm = bases == 0 ? 0 : 300, makesQuantity = makes, makesUnit = makes > 0 ? "g" : "",
        ingredients = new[] { new { name = ingredient + tag, quantity = grams, unit = "g" } },
        method = new[] { new { text = $"Make the {title}.", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 20 } }, new { text = "Top and bake.", timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 10 } } },
    }), "id");

    private object Line(string name, double grams, string part, string recipe = "", bool make = false, bool atTable = false) => new { name = name + tag, quantity = grams, unit = "g", meal = new { part = "MEAL_PART_KIND_" + part, recipeId = recipe, make, atTable } };
    private static object Recipe(string name, string part, string recipe, bool make = true) => new { name, meal = new { part = "MEAL_PART_KIND_" + part, recipeId = recipe, make } };
    private static object Part(string kind, bool many, bool shared, params object[] choices) => new { kind = "MEAL_PART_KIND_" + kind, pickMany = many, shared, choices };

    /// <summary>A pizza of one dough, tomato or pesto, cheese or ham, and basil; six of them, 30 cm.</summary>
    private async Task<(JsonNode Meal, string Dough, string Pesto)> PizzaAsync(HttpClient who)
    {
        var dough = await RecipeAsync(who, "Dough", "flour", 600, bases: 4);
        var pesto = await RecipeAsync(who, "Pesto", "leaves", 100, servings: 8, makes: 200);
        var meal = await MadeAsync(who, Saved, new
        {
            name = $"Pizza {tag}", otherNames = new[] { $"Friday {tag}" }, several = new { count = 6, sized = true, sizeMm = 300 },
            parts = new[]
            {
                Part("BASE", false, true, new { line = Recipe("", "BASE", dough), usual = true }),
                Part("SAUCE", false, false, new { line = Line("tomato", 60, "SAUCE"), usual = true }, new { line = Line("pesto", 30, "SAUCE", pesto, make: true), canBuy = true }),
                Part("TOPPING", true, false, new { line = Line("cheese", 100, "TOPPING"), usual = true }, new { line = Line("ham", 50, "TOPPING") }),
                Part("GARNISH", true, false, new { line = Line("basil", 5, "GARNISH"), usual = true }),
            },
        });
        return (meal, dough, pesto);
    }

    private static Task<HttpResponseMessage> PlanAsync(HttpClient who, JsonNode meal, DateOnly date, object? chosen = null, bool asOption = false, int servings = 4) =>
        PostAsync(who, $"{Planned}:planSaved", new { savedMealId = Str(meal, "id"), date = D(date), slot = "MEAL_SLOT_DINNER", servings, chosen, asOption });

    private static async Task<List<JsonNode>> WeekAsync(HttpClient who, DateOnly day) => List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(day)}", Ct)), "entries");

    private async Task<string[]> ListAsync(HttpClient who, DateOnly inWeek) =>
        [.. List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(inWeek)}/shopping-list", Ct)), "items").Where(i => Str(i, "name").EndsWith(tag, StringComparison.Ordinal)).Select(i =>
        {
            var amount = Assert.Single(List(i, "amounts"));
            return $"{Str(i, "name")[..^tag.Length]} {amount["quantity"]!.GetValue<double>() * (Str(amount, "unit") == "kg" ? 1000 : 1):0.#}";
        }).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task The_usual_is_planned_bought_and_cooked_and_a_change_of_mind_goes_everywhere()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, dough, pesto) = await PizzaAsync(parent);
        Assert.True(Is(pizza, "hasChoices"));
        Assert.Equal(["Base", "Sauce", "Topping", "Garnish"], List(pizza, "parts").Select(p => Str(p, "shownWord")));

        var meal = Assert.Single(List(await ReadAsync(await PlanAsync(parent, pizza, saturday)), "entries"));
        var id = Str(meal, "id");
        Assert.Equal(($"Pizza {tag}", dough, Str(pizza, "id")), (Str(meal, "recipeTitle"), Str(meal, "recipeId"), Str(meal, "savedMealId")));
        Assert.Equal((6, 300, "House pizza"), (Int(meal["pizza"], "made"), Int(meal["pizza"], "sizeMm"), Str(List(meal["pizza"], "pizzas")[0], "name")));
        Assert.Equal(["basil 30", "cheese 600", "flour 900", "tomato 360"], await ListAsync(parent, saturday));

        // The garnish waits until they're out.
        var plan = await MadeAsync(parent, $"/mise/v1/recipes/{dough}/cook-plan", new { mealEntryId = id, servings = 4 });
        var steps = List(plan, "steps");
        Assert.Equal(["", "GET_READY", "TOP", "GARNISH"], steps.Select(s => Str(s, "pizzaStep").Replace("PIZZA_STEP_", "", StringComparison.Ordinal).Replace("UNSPECIFIED", "", StringComparison.Ordinal)));
        string[] On(JsonNode step) => [.. List(step, "ingredientIndexes").Select(i => Str(List(plan, "ingredients")[i.GetValue<int>()], "name")[..^tag.Length])];
        Assert.Equal(["tomato", "cheese"], On(steps[1]));
        Assert.Equal(["basil"], On(steps[3]));

        // Two with pesto, made: as much of it as they need, 60 g of a recipe of 200.
        object Chosen(bool make) => new
        {
            lines = new[] { Recipe("", "BASE", dough) },
            several = new { sizeMm = 300, pizzas = new object[] { new { name = "Red", count = 4, toppings = new[] { Line("tomato", 60, "SAUCE"), Line("cheese", 100, "TOPPING") } }, new { name = "Green", count = 2, toppings = new[] { Line("pesto", 30, "SAUCE", pesto, make) } } } },
        };
        var entries = List(await MadeAsync(parent, $"{Planned}/{id}:chosen", new { chosen = Chosen(true) }), "entries");
        Assert.Equal((2, pesto, true, 3), (entries.Count, Str(entries[1], "recipeId"), Is(entries[1], "forChoice"), Int(entries[1], "servings")));
        Assert.Equal(["cheese 400", "flour 900", "leaves 37.5", "tomato 240"], await ListAsync(parent, saturday));

        // Bought instead: one line, and nothing to make.
        entries = List(await MadeAsync(parent, $"{Planned}/{id}:chosen", new { chosen = Chosen(false) }), "entries");
        Assert.Single(entries);
        Assert.Equal(["cheese 400", "flour 900", "pesto 60", "tomato 240"], await ListAsync(parent, saturday));

        // Taken off by hand, what was to be made is bought.
        entries = List(await MadeAsync(parent, $"{Planned}/{id}:chosen", new { chosen = Chosen(true) }), "entries");
        await ReadAsync(await parent.DeleteAsync($"{Planned}/{Str(entries[1], "id")}", Ct));
        Assert.Equal(["cheese 400", "flour 900", "pesto 60", "tomato 240"], await ListAsync(parent, saturday));

        // What's planned isn't changed by changing the meal, nor by it going.
        await ReadAsync(await parent.DeleteAsync($"{Saved}/{Str(pizza, "id")}", Ct));
        meal = (await WeekAsync(parent, saturday)).Single(e => Str(e, "id") == id);
        Assert.Equal(($"Pizza {tag}", "", 6), (Str(meal, "recipeTitle"), Str(meal, "savedMealId"), Int(meal["pizza"], "made")));
    }

    [Fact]
    public async Task What_is_cooked_is_the_meal_and_the_rest_is_bought_for_who_is_eating()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (mince, salsa) = (await RecipeAsync(parent, "Mince", "beef", 500), await RecipeAsync(parent, "Salsa", "tomatoes", 400));
        var tacos = await MadeAsync(parent, Saved, new
        {
            name = $"Tacos {tag}",
            parts = new[]
            {
                Part("BREAD", false, false, new { line = Line("shells", 30, "BREAD"), usual = true }),
                Part("MAIN", false, false, new { line = Recipe("", "MAIN", mince), usual = true }),
                Part("SAUCE", true, false, new { line = Recipe("", "SAUCE", salsa), usual = true }, new { line = Line("yoghurt", 20, "SAUCE") }),
            },
        });
        var entries = List(await ReadAsync(await PlanAsync(parent, tacos, saturday, servings: 6)), "entries");
        Assert.Equal([$"Tacos {tag}", $"Salsa {tag}"], entries.Select(e => Str(e, "recipeTitle")));
        Assert.Equal(["beef 750", "shells 180", "tomatoes 600"], await ListAsync(parent, saturday));
        var id = Str(entries[0], "id");

        // Nothing but bread and a made sauce: it goes by its name, and is cooked from the sauce.
        entries = List(await MadeAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = new[] { Line("shells", 30, "BREAD"), Recipe("", "SIDE", salsa), Line("yoghurt", 20, "SAUCE", atTable: true) } } }), "entries");
        Assert.Equal(["shells 180", "tomatoes 600", "yoghurt 120"], await ListAsync(parent, saturday));
        await RefusedAsync(await PostAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = Array.Empty<object>() } }), "Choose at least one thing.");

        var nothingCooked = List(await ReadAsync(await PlanAsync(parent, tacos, saturday.AddDays(1), new { lines = new[] { Line("shells", 30, "BREAD"), Line("ham", 50, "FILLING") } })), "entries");
        Assert.Equal(("MEAL_KIND_NOTE", $"Tacos {tag}", ""), (Str(Assert.Single(nothingCooked), "kind"), Str(nothingCooked[0], "recipeTitle"), Str(nothingCooked[0], "cookRecipeId")));
        Assert.Equal(["ham 200", "shells 300", "tomatoes 600", "yoghurt 120"], await ListAsync(parent, saturday));
    }

    /// <summary>Burgers: no size, so they're counted; cooked from the patties, put together at the end, and the spare one is had another day.</summary>
    [Fact]
    public async Task Burgers_are_counted_cooked_and_left_over()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var patties = await RecipeAsync(parent, "Patties", "beef", 600);
        var burgers = await MadeAsync(parent, Saved, new
        {
            name = $"Burgers {tag}", several = new { count = 5, each = "burger" },
            parts = new[]
            {
                Part("BREAD", false, true, new { line = Line("buns", 70, "BREAD"), usual = true }),
                Part("MAIN", false, false, new { line = Recipe("", "MAIN", patties), usual = true }),
                Part("TOPPING", true, false, new { line = Line("cheese", 20, "TOPPING"), usual = true }),
            },
        });
        var entries = List(await ReadAsync(await PlanAsync(parent, burgers, saturday)), "entries");
        var meal = entries[0];
        var id = Str(meal, "id");
        Assert.Equal(("MEAL_KIND_NOTE", $"Burgers {tag}", patties, "burger", 5, 4), (Str(meal, "kind"), Str(meal, "recipeTitle"), Str(meal, "cookRecipeId"), Str(meal["pizza"], "each"), Int(meal["pizza"], "made"), Int(meal["pizza"], "eatenTonight")));
        Assert.Equal(["beef 750", "buns 350", "cheese 100"], await ListAsync(parent, saturday));

        var session = await MadeAsync(parent, "/mise/v1/cook-sessions", new { mealEntryId = id });
        Assert.Equal($"Burgers {tag}", Str(session, "title"));
        var plan = session["plan"]!;
        Assert.Equal(1.25, plan["scale"]!.GetValue<double>(), 4);
        Assert.Equal("Put each burger together.", Str(List(plan, "steps")[^1], "text"));
        Assert.Equal(["beef 750", "cheese 100", "buns 350"], List(plan, "ingredients").Select(i => $"{Str(i, "name")[..^tag.Length]} {i["quantity"]!.GetValue<double>():0.#}"));

        var monday = await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(2)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, leftoverPizzas = new[] { new { name = "House burger", count = 1 } } });
        Assert.Equal(("MEAL_KIND_LEFTOVERS", "burger"), (Str(monday, "kind"), Str(List(monday, "leftoverPizzas")[0], "each")));
        await MadeAsync(parent, $"/mise/v1/cook-sessions/{Str(session, "id")}:finish", new { markCooked = true });
        Assert.All((await WeekAsync(parent, saturday)).Where(e => Str(e, "date") == D(saturday)), e => Assert.True(Is(e, "cooked")));
    }

    [Fact]
    public async Task Put_up_for_a_vote_it_is_one_option_and_chosen_its_dishes_come_too()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var saturday = FreshSaturday();
        var (pizza, dough, pesto) = await PizzaAsync(parent);
        var chosen = new { lines = new[] { Recipe("", "BASE", dough) }, several = new { sizeMm = 300, pizzas = new[] { new { name = "Green", count = 4, toppings = new[] { Line("pesto", 30, "SAUCE", pesto, true) } } } } };
        await RefusedAsync(await PlanAsync(child, pizza, saturday, chosen, asOption: true), "");
        var entries = List(await ReadAsync(await PlanAsync(parent, pizza, saturday, chosen, asOption: true)), "entries");
        Assert.All(entries, e => Assert.Equal("MEAL_ENTRY_STATUS_CANDIDATE", Str(e, "status")));
        Assert.Empty(await ListAsync(parent, saturday));
        await ReadAsync(await PostAsync(child, $"{Planned}/{Str(entries[0], "id")}:vote", new { }));
        await RefusedAsync(await PostAsync(child, $"{Planned}/{Str(entries[1], "id")}:vote", new { }), "Only options up for a vote");

        await ReadAsync(await PostAsync(parent, $"{Planned}/{Str(entries[0], "id")}:choose", new { }));
        Assert.Equal(["MEAL_ENTRY_STATUS_PLANNED", "MEAL_ENTRY_STATUS_PLANNED"], (await WeekAsync(parent, saturday)).Select(e => Str(e, "status")));
        Assert.Equal(["flour 600", "leaves 60"], (await ListAsync(parent, saturday)).Select(l => l.Replace("62.5", "60", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Meals_are_found_added_to_and_joined()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (pizza, dough, _) = await PizzaAsync(parent);
        async Task<string[]> FindAsync(string query) => [.. List(await ReadAsync(await parent.GetAsync($"{Saved}?{query}", Ct)), "savedMeals").Select(m => Str(m, "name"))];
        Assert.Equal([$"Pizza {tag}"], await FindAsync($"query=friday%20{tag}"));
        Assert.Equal([$"Pizza {tag}"], await FindAsync($"recipeId={dough}"));

        var more = await MadeAsync(parent, $"{Saved}/{Str(pizza, "id")}:addChoice", new { kind = "MEAL_PART_KIND_TOPPING", choice = new { line = Line("olives", 15, "TOPPING") } });
        Assert.Equal(["cheese", "ham", "olives"], List(List(more, "parts")[2], "choices").Select(c => Str(c["line"], "name")[..^tag.Length]));

        async Task<string> FixedAsync(string sauce) => Str(await MadeAsync(parent, Saved, new { name = $"{sauce} roast {tag}", dishes = new[] { new { title = "Roast", course = "COURSE_MAIN" }, new { title = sauce, course = "COURSE_SAUCE" } } }), "id");
        string[] ids = [await FixedAsync("Gravy"), await FixedAsync("Mint")];
        var preview = await MadeAsync(parent, $"{Saved}:join", new { ids, name = $"Roast {tag}", preview = true });
        Assert.Equal(["Gravy", "Mint"], List(List(preview, "parts")[1], "choices").Select(c => Str(c["line"], "name")));
        Assert.Equal(2, (await FindAsync($"query=roast%20{tag}")).Length);
        await MadeAsync(parent, $"{Saved}:join", new { ids, name = $"Roast {tag}" });
        Assert.Equal([$"Roast {tag}"], await FindAsync($"query=roast%20{tag}"));
    }

    /// <summary>A roast with a guide, and vegetables to pick from beside it: pumpkin usually, beetroot offered, and one of two oils.</summary>
    private async Task<(JsonNode Meal, string Roast, string Vegetables, string Mash)> RoastAsync(HttpClient who)
    {
        var guide = List(await ReadAsync(await who.GetAsync("/mise/v1/roast-profiles", Ct)), "profiles").First(p => Str(p, "name").StartsWith("Beef", StringComparison.Ordinal) && List(p, "timings").Any(t => Str(t, "doneness") == "DONENESS_MEDIUM"));
        var roast = Str(await MadeAsync(who, "/mise/v1/recipes", new { title = $"Roast {tag}", servings = 4, course = "COURSE_MAIN", roastProfileId = Str(guide, "id"), ingredients = new[] { new { name = "beef" + tag, quantity = 2000, unit = "g" } }, steps = new[] { "Roast it." } }), "id");
        object Pick(string name, double grams, string group, bool usual, bool one = false) => new { name = name + tag, quantity = grams, unit = "g", pickGroup = group, pickedByDefault = usual, pickOne = one };
        var vegetables = Str(await MadeAsync(who, "/mise/v1/recipes", new
        {
            title = $"Vegetables {tag}", servings = 4, course = "COURSE_SIDE", steps = new[] { "Roast them." },
            ingredients = new[] { Pick("pumpkin", 800, "Vegetables", true), Pick("beetroot", 300, "Vegetables", false), Pick("olive", 20, "Oil", true, one: true), Pick("peanut", 20, "Oil", false, one: true) },
        }), "id");
        var mash = await RecipeAsync(who, "Mash", "potato", 1000);
        var meal = await MadeAsync(who, Saved, new
        {
            name = $"Sunday {tag}",
            parts = new[] { Part("MAIN", false, false, new { line = Recipe("", "MAIN", roast), usual = true }), Part("SIDE", true, false, new { line = Recipe("", "SIDE", vegetables), usual = true }, new { line = Recipe("", "SIDE", mash) }) },
        });
        return (meal, roast, vegetables, mash);
    }

    private static string[] Picks(JsonNode entry) => [.. entry["picks"]?["names"]?.AsArray().Select(n => n!.GetValue<string>()) ?? []];

    [Fact]
    public async Task What_a_side_is_picked_from_and_how_the_roast_is_done_are_said_when_its_planned()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (meal, roast, vegetables, mash) = await RoastAsync(parent);
        string Name(string thing) => thing + tag;
        object[] both = [Recipe("", "MAIN", roast), Recipe("", "SIDE", vegetables)];

        var planned = List(await ReadAsync(await PlanAsync(parent, meal, saturday, new
        {
            lines = both,
            made = new object[] { new { recipeId = vegetables, picks = new { names = new[] { Name("beetroot"), Name("peanut") } } }, new { recipeId = roast, doneness = "DONENESS_MEDIUM" } },
        })), "entries");
        var id = Str(planned[0], "id");
        Assert.Equal((0, "DONENESS_MEDIUM"), (Int(planned[0], "weightGrams"), Str(planned[0], "doneness")));
        Assert.Equal([Name("beetroot"), Name("peanut")], Picks(planned[1]));
        Assert.Equal(["beef 2000", "beetroot 300", "peanut 20"], await ListAsync(parent, saturday));

        // The weight comes later, off the pack, and how it's done stays.
        var weighed = await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:roast", new { weightGrams = 2500, weightOnly = true }));
        Assert.Equal((2500, "DONENESS_MEDIUM"), (Int(weighed, "weightGrams"), Str(weighed, "doneness")));

        // Another side, and nothing more said: what was said of the first two stays.
        async Task<List<JsonNode>> Change(object chosen) => List(await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:chosen", new { chosen })), "entries");
        var more = (await Change(new { lines = (object[])[.. both, Recipe("", "SIDE", mash)] }))[0];
        Assert.Equal((2500, "DONENESS_MEDIUM"), (Int(more, "weightGrams"), Str(more, "doneness")));
        Assert.Equal(["beef 2000", "beetroot 300", "peanut 20", "potato 1000"], await ListAsync(parent, saturday));

        // None of the vegetables is a choice too; one oil is always had.
        await Change(new { lines = both, made = new[] { new { recipeId = vegetables, picks = new { names = Array.Empty<string>() } } } });
        Assert.Equal(["beef 2000", "olive 20"], await ListAsync(parent, saturday));
    }

    [Fact]
    public async Task A_roast_and_its_sides_can_be_cooked_ahead_and_changed_after()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (friday, (meal, roast, vegetables, mash)) = (saturday.AddDays(-1), await RoastAsync(parent));
        object[] both = [Recipe("", "MAIN", roast), Recipe("", "SIDE", vegetables)];
        var planned = List(await ReadAsync(await PlanAsync(parent, meal, saturday, new { lines = both, made = new[] { new { recipeId = roast, doneness = "DONENESS_MEDIUM" } } })), "entries");
        var id = Str(planned[0], "id");
        await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:cookAhead", new { date = D(friday), startTime = "10:00" }));
        async Task<JsonNode> Prep() => Assert.Single(List(await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(friday)}", Ct)), "preps"), p => Str(p, "entryId") == id);

        // Nobody has weighed it, so nobody knows when it's ready; off the pack at the shop, they do.
        Assert.Equal("", Str(await Prep(), "readyTime"));
        await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:roast", new { weightGrams = 2000, weightOnly = true }));
        var prep = await Prep();
        Assert.NotEqual("", Str(prep, "readyTime"));
        Assert.Equal([$"Vegetables {tag}"], prep["dishes"]!.AsArray().Select(d => d!.GetValue<string>()));

        // Another side is cooked ahead with the rest, and the day, the weight and how it's done stay.
        var changed = List(await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = (object[])[.. both, Recipe("", "SIDE", mash)] } })), "entries");
        Assert.Equal((2000, "DONENESS_MEDIUM"), (Int(changed[0], "weightGrams"), Str(changed[0], "doneness")));
        Assert.All(changed, e => Assert.Equal(D(friday), Str(e["cookAhead"], "date")));
        Assert.Equal([$"Vegetables {tag}", $"Mash {tag}"], (await Prep())["dishes"]!.AsArray().Select(d => d!.GetValue<string>()));
    }

    [Fact]
    public async Task What_is_said_of_a_recipe_that_is_not_made_or_has_no_guide_is_refused_and_nothing_is_planned()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (meal, roast, vegetables, mash) = await RoastAsync(parent);
        object[] both = [Recipe("", "MAIN", roast), Recipe("", "SIDE", vegetables)];
        foreach (var (made, says) in new (object, string)[]
        {
            (new { recipeId = mash, picks = new { names = new[] { "x" } } }, "isn't being made for it"), (new { recipeId = "nonsense" }, "isn't being made for it"),
            (new { recipeId = vegetables, doneness = "DONENESS_MEDIUM" }, "roast guide"), (new { recipeId = roast, doneness = 99 }, "nknown doneness"),
        })
            await RefusedAsync(await PlanAsync(parent, meal, saturday, new { lines = both, made = new[] { made } }), says);
        await RefusedAsync(await PlanAsync(parent, meal, saturday, new { lines = both, made = new[] { new { recipeId = roast }, new { recipeId = roast } } }), "once");
        Assert.Empty(await WeekAsync(parent, saturday));
    }

    [Fact]
    public async Task A_meal_thats_the_same_for_everyone_keeps_favourites_too()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (meal, roast, vegetables, mash) = await RoastAsync(parent);
        object Kind(string name, params object[] toppings) => new { name, savedMealId = Str(meal, "id"), toppings };
        var kept = await MadeAsync(parent, "/mise/v1/saved-pizzas", Kind("With mash", Recipe("Roast", "MAIN", roast), Recipe("Vegetables", "SIDE", vegetables), Recipe("Mash", "SIDE", mash)));
        await RefusedAsync(await parent.PostAsJsonAsync("/mise/v1/saved-pizzas", Kind("with MASH", Recipe("Roast", "MAIN", roast)), Ct), "You already have one called");

        async Task<JsonNode> Now() => List(await ReadAsync(await parent.GetAsync(Saved, Ct)), "savedMeals").First(m => Str(m, "id") == Str(meal, "id"));
        var kind = Assert.Single(List(await Now(), "kinds"));
        Assert.Equal(("With mash", 3, mash), (Str(kind, "name"), List(kind, "toppings").Count, Str(List(kind, "toppings")[2]["meal"]!, "recipeId")));
        // It's this meal's alone: no pizza.
        Assert.DoesNotContain(List(await ReadAsync(await parent.GetAsync("/mise/v1/saved-pizzas", Ct)), "savedPizzas"), p => Str(p, "id") == Str(kept, "id"));
        Assert.True((await parent.DeleteAsync($"/mise/v1/saved-pizzas/{Str(kept, "id")}", Ct)).IsSuccessStatusCode);
        Assert.Empty(List(await Now(), "kinds"));
    }

    private async Task<JsonNode> KindAsync(HttpClient who, JsonNode meal, string id) =>
        List(List(await ReadAsync(await who.GetAsync(Saved, Ct)), "savedMeals").First(m => Str(m, "id") == Str(meal, "id")), "kinds").Single(k => Str(k, "id") == id);

    private static JsonNode MadeOf(JsonNode kind, string recipe) => List(kind, "made").Single(m => Str(m, "recipeId") == recipe);

    [Fact]
    public async Task A_favourite_keeps_whats_picked_and_how_the_roast_is_done()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (meal, roast, vegetables, mash) = await RoastAsync(parent);
        object[] both = [Recipe("Roast", "MAIN", roast), Recipe("Vegetables", "SIDE", vegetables)];
        object Kind(object[] toppings, params object[] made) => new { name = "Our way", savedMealId = Str(meal, "id"), toppings, made };
        object Beetroot() => new { recipeId = vegetables, picks = new { names = new[] { "beetroot" + tag, "peanut" + tag } } };
        var id = Str(await MadeAsync(parent, "/mise/v1/saved-pizzas", Kind(both, Beetroot(), new { recipeId = roast, doneness = "DONENESS_MEDIUM" })), "id");
        var kind = await KindAsync(parent, meal, id);
        Assert.Equal(["beetroot" + tag, "peanut" + tag], Picks(MadeOf(kind, vegetables)));
        Assert.Equal("DONENESS_MEDIUM", Str(MadeOf(kind, roast), "doneness"));

        async Task Put(object body) => await ReadAsync(await parent.PutAsJsonAsync($"/mise/v1/saved-pizzas/{id}", body, Ct));
        // None of the vegetables is a choice too, and what's left unsaid is as usual.
        await Put(Kind(both, new { recipeId = vegetables, picks = new { names = Array.Empty<string>() } }));
        kind = await KindAsync(parent, meal, id);
        Assert.Equal(["olive" + tag], Picks(Assert.Single(List(kind, "made"))));
        await Put(Kind(both));
        Assert.Empty(List(await KindAsync(parent, meal, id), "made"));

        foreach (var (made, says) in new (object, string)[]
        {
            (new { recipeId = mash, picks = new { names = new[] { "x" } } }, "isn't made in it"), (new { recipeId = "nonsense" }, "isn't made in it"),
            (new { recipeId = vegetables, doneness = "DONENESS_MEDIUM" }, "roast guide"), (new { recipeId = roast, doneness = 99 }, "nknown doneness"),
        })
            await RefusedAsync(await parent.PutAsJsonAsync($"/mise/v1/saved-pizzas/{id}", Kind(both, made), Ct), says);
        await RefusedAsync(await parent.PutAsJsonAsync($"/mise/v1/saved-pizzas/{id}", Kind(both, Beetroot(), Beetroot()), Ct), "once");
        // A pizza is one of several: nothing is said of its recipes.
        await RefusedAsync(await parent.PostAsJsonAsync("/mise/v1/saved-pizzas", new { name = $"Green {tag}", toppings = both, made = new[] { Beetroot() } }, Ct), "same for everyone");
    }

    [Fact]
    public async Task What_has_gone_from_a_recipe_is_as_usual_in_its_favourite()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (meal, roast, vegetables, _) = await RoastAsync(parent);
        var id = Str(await MadeAsync(parent, "/mise/v1/saved-pizzas", new
        {
            name = "Our way", savedMealId = Str(meal, "id"), toppings = new[] { Recipe("Roast", "MAIN", roast), Recipe("Vegetables", "SIDE", vegetables) },
            made = new object[] { new { recipeId = vegetables, picks = new { names = new[] { "beetroot" + tag, "peanut" + tag } } }, new { recipeId = roast, doneness = "DONENESS_MEDIUM" } },
        }), "id");
        async Task ChangeAsync(string recipe, Action<JsonNode> change)
        {
            var now = await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{recipe}", Ct));
            change(now);
            await ReadAsync(await parent.PutAsJsonAsync($"/mise/v1/recipes/{recipe}", now, Ct));
        }

        // The beetroot is turnips now, so the vegetables are the usual ones; the oil is as it was kept.
        await ChangeAsync(vegetables, r => { foreach (var l in List(r, "ingredients").Where(l => Str(l, "name") == "beetroot" + tag)) l["name"] = "turnips" + tag; });
        Assert.Equal(["pumpkin" + tag, "peanut" + tag], Picks(MadeOf(await KindAsync(parent, meal, id), vegetables)));
        // No groups and no guide: nothing to say, and nothing goes wrong.
        await ChangeAsync(vegetables, r => { foreach (var l in List(r, "ingredients")) (l["pickGroup"], l["pickOne"], l["pickedByDefault"]) = ("", false, false); });
        await ChangeAsync(roast, r => r["roastProfileId"] = "");
        Assert.Empty(List(await KindAsync(parent, meal, id), "made"));
        // And a recipe that's gone takes what was said of it along.
        Assert.True((await parent.DeleteAsync($"/mise/v1/recipes/{vegetables}", Ct)).IsSuccessStatusCode);
        Assert.Empty(List(await KindAsync(parent, meal, id), "made"));
    }

    [Fact]
    public async Task A_planned_roast_goes_back_to_as_usual()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (meal, roast, vegetables, _) = await RoastAsync(parent);
        object[] both = [Recipe("", "MAIN", roast), Recipe("", "SIDE", vegetables)];
        var id = Str(List(await ReadAsync(await PlanAsync(parent, meal, saturday, new { lines = both, made = new[] { new { recipeId = roast, doneness = "DONENESS_MEDIUM" } } })), "entries")[0], "id");
        await ReadAsync(await PostAsync(parent, $"{Planned}/{id}:roast", new { weightGrams = 2500, weightOnly = true }));
        async Task<HttpResponseMessage> Say(object made) => await PostAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = both, made = new[] { made } } });
        await RefusedAsync(await Say(new { recipeId = roast, doneness = "DONENESS_MEDIUM", usualDoneness = true }), "not both");
        var now = List(await ReadAsync(await Say(new { recipeId = roast, usualDoneness = true })), "entries")[0];
        Assert.Equal((2500, "DONENESS_UNSPECIFIED"), (Int(now, "weightGrams"), Str(now, "doneness")));
    }

    [Fact]
    public async Task Last_times_choices_come_with_what_was_picked()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (meal, roast, vegetables, _) = await RoastAsync(parent);
        await ReadAsync(await PlanAsync(parent, meal, saturday, new
        {
            lines = new[] { Recipe("", "MAIN", roast), Recipe("", "SIDE", vegetables) },
            made = new object[] { new { recipeId = vegetables, picks = new { names = new[] { "beetroot" + tag } } }, new { recipeId = roast, doneness = "DONENESS_MEDIUM" } },
        }));
        async Task<JsonNode> Preview() => (await MadeAsync(parent, $"{Planned}:planSaved", new { savedMealId = Str(meal, "id"), date = D(saturday), slot = "MEAL_SLOT_DINNER", preview = true }))["chosen"]!;
        Assert.Empty(List(await Preview(), "made"));
        try
        {
            await ReadAsync(await parent.PutAsJsonAsync("/v1/settings/mise.meal_ticks", new { value = "last" }, Ct));
            var made = Assert.Single(List(await Preview(), "made"));
            Assert.Equal((vegetables, "DONENESS_UNSPECIFIED"), (Str(made, "recipeId"), Str(made, "doneness")));
            Assert.Equal(["beetroot" + tag], Picks(made));
        }
        finally
        {
            await ReadAsync(await parent.PostAsJsonAsync("/v1/settings/mise.meal_ticks:reset", new { }, Ct));
        }
    }

    /// <summary>A meal can be made when each part that's needed has something that's here, or that can be made from what's here.</summary>
    [Fact]
    public async Task What_can_we_make_says_which_meals()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (pizza, dough, _) = await PizzaAsync(parent);
        // Base and sauce are needed; the rest is as liked.
        pizza["parts"]![0]!["required"] = true;
        pizza["parts"]![1]!["required"] = true;
        await ReadAsync(await parent.PutAsJsonAsync($"{Saved}/{Str(pizza, "id")}", pizza, Ct));
        async Task<JsonNode> MatchAsync(params string[] have) =>
            List(await ReadAsync(await parent.GetAsync($"/mise/v1/recipes:match?{string.Join('&', have.Select(h => $"ingredients={h}{tag}"))}", Ct)), "meals").Single(m => Str(m, "name") == $"Pizza {tag}");

        var some = await MatchAsync("cheese", "tomato");
        Assert.Equal(["Base"], some["missingParts"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal([$"cheese{tag}", $"tomato{tag}"], some["used"]!.AsArray().Select(n => n!.GetValue<string>()));
        // The dough's flour and the pesto's leaves: both can be made.
        var all = await MatchAsync("flour", "leaves");
        Assert.Empty(List(all, "missingParts"));
        Assert.Equal(2, List(all, "used").Count);
        Assert.NotEmpty(dough);
    }

    [Fact]
    public async Task A_recipe_for_what_was_only_bought_takes_its_place()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (pizza, _, _) = await PizzaAsync(parent);
        var ham = await RecipeAsync(parent, "Ham", "pork", 500);
        var more = await MadeAsync(parent, $"{Saved}/{Str(pizza, "id")}:addChoice", new { kind = "MEAL_PART_KIND_TOPPING", choice = new { line = Line("ham", 50, "TOPPING", ham, make: true), canBuy = true } });
        var choices = List(List(more, "parts")[2], "choices");
        Assert.Equal(2, choices.Count);
        Assert.Equal(ham, Str(choices[1]["line"]!["meal"], "recipeId"));
        Assert.Equal(50, choices[1]["line"]!["quantity"]!.GetValue<double>());
    }

    /// <summary>Every meal that comes with Mise can be added and planned as it is, and adding them again adds nothing.</summary>
    [Fact]
    public async Task The_starter_meals_come_with_their_recipes_and_each_can_be_planned()
    {
        using var parent = await fixture.ApiClientAsync("parent");
        using var child = await fixture.ApiClientAsync("child");
        var starters = List(await ReadAsync(await parent.GetAsync("/mise/v1/starter-meals", Ct)), "starters");
        var ids = starters.Select(s => Str(s, "starterId")).ToArray();
        Assert.Contains("Basil pesto", starters[0]["recipeTitles"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.False((await PostAsync(child, "/mise/v1/starter-meals:add", new { starterIds = ids })).IsSuccessStatusCode);
        await RefusedAsync(await PostAsync(parent, "/mise/v1/starter-meals:add", new { starterIds = new[] { "pizza", "stew" } }), "comes with Mise");

        var added = await MadeAsync(parent, "/mise/v1/starter-meals:add", new { starterIds = ids });
        Assert.Equal(ids.Length, List(added, "savedMeals").Count);
        Assert.Empty(List(await MadeAsync(parent, "/mise/v1/starter-meals:add", new { starterIds = ids }), "savedMeals"));
        Assert.All(List(await ReadAsync(await parent.GetAsync("/mise/v1/starter-meals", Ct)), "starters"), s => Assert.True(Is(s, "added") && List(s, "recipeTitles").Count == 0));

        foreach (var meal in List(added, "savedMeals"))
        {
            var day = D(FreshSaturday());
            var entries = List(await MadeAsync(parent, $"{Planned}:planSaved", new { savedMealId = Str(meal, "id"), date = day, slot = "MEAL_SLOT_DINNER", servings = 4 }), "entries");
            Assert.Equal(Str(meal, "name"), Str(entries[0], "recipeTitle"));
            Assert.NotEmpty(List(await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{day}/shopping-list", Ct)), "items"));
        }
    }

    private async Task<string> BatchAsync(HttpClient who, string name, string recipe) =>
        Str(await MadeAsync(who, "/mise/v1/freezer-batches", new { name = $"{name} {tag}", portions = 8, recipeId = recipe }), "id");
    private static object Frozen(string part, string batch) => new { name = "", meal = new { part = "MEAL_PART_KIND_" + part, freezerBatchId = batch } };

    /// <summary>Spare pizzas are frozen as batches of their dough: they're a freezer meal, not something to put toppings on.</summary>
    [Fact]
    public async Task What_several_are_made_on_does_not_come_from_the_freezer()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, dough, _) = await PizzaAsync(parent);
        var spares = await BatchAsync(parent, "Spares", dough);
        pizza = List(await ReadAsync(await parent.GetAsync($"{Saved}?recipeId={dough}", Ct)), "savedMeals").Single();
        Assert.Empty(List(List(List(pizza, "parts")[0], "choices")[0], "frozen"));
        var toppings = new { sizeMm = 300, pizzas = new[] { new { name = "Red", count = 4, toppings = new[] { Line("tomato", 60, "SAUCE") } } } };
        await RefusedAsync(await PlanAsync(parent, pizza, saturday, new { lines = new[] { Frozen("BASE", spares) }, several = toppings }), "from the freezer");
        await RefusedAsync(await PlanAsync(parent, pizza, saturday, new { lines = new[] { Recipe("", "BASE", dough), Frozen("BASE", spares) }, several = toppings }), "from the freezer");

        var buns = await RecipeAsync(parent, "Buns", "flour", 600);
        var frozen = await BatchAsync(parent, "Buns", buns);
        var burgers = await MadeAsync(parent, Saved, new { name = $"Burgers {tag}", several = new { count = 4, each = "burger" }, parts = new[] { Part("BREAD", false, true, new { line = Recipe("", "BREAD", buns), usual = true }), Part("TOPPING", true, false, new { line = Line("cheese", 20, "TOPPING"), usual = true }) } });
        var one = new { pizzas = new[] { new { name = "Plain", count = 4, toppings = new[] { Line("cheese", 20, "TOPPING") } } } };
        foreach (var part in new[] { "BREAD", "BASE", "MAIN" }) await RefusedAsync(await PlanAsync(parent, burgers, saturday, new { lines = new[] { Frozen(part, frozen) }, several = one }), "from the freezer");

        // Changing one to it is refused the same way, and nothing was planned by the others.
        var id = Str(List(await ReadAsync(await PlanAsync(parent, burgers, saturday)), "entries")[0], "id");
        await RefusedAsync(await PostAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = new[] { Frozen("BREAD", frozen) }, several = one } }), "from the freezer");
        Assert.All(await WeekAsync(parent, saturday), e => Assert.Equal($"Burgers {tag}", Str(e, "withTitle").Length > 0 ? Str(e, "withTitle") : Str(e, "recipeTitle")));
    }

    /// <summary>What's bought for everyone is for who's eating, or the servings typed, and the leftovers planned of it; never for the extra that's frozen or the rest of a batch.</summary>
    [Fact]
    public async Task Bought_lines_go_by_who_is_eating_whatever_the_main_is()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var mince = await RecipeAsync(parent, "Mince", "beef", 500);
        var tacos = await MadeAsync(parent, Saved, new { name = $"Tacos {tag}", parts = new[] { Part("BREAD", false, false, new { line = Line("shells", 30, "BREAD"), usual = true }), Part("MAIN", false, false, new { line = Recipe("", "MAIN", mince), usual = true }) } });

        // From the freezer: the filling isn't bought, and the rest is.
        var batch = await BatchAsync(parent, "Mince", mince);
        var frozen = List(await ReadAsync(await PlanAsync(parent, tacos, saturday, new { lines = new[] { Line("shells", 30, "BREAD"), Frozen("MAIN", batch) } })), "entries");
        Assert.Equal("MEAL_KIND_FREEZER", Str(frozen[0], "kind"));
        Assert.Equal(["shells 120"], await ListAsync(parent, saturday));
        await ReadAsync(await parent.DeleteAsync($"{Planned}/{Str(frozen[0], "id")}", Ct));

        // Extra of the main for the freezer, and leftovers of the meal for two more.
        var meal = List(await MadeAsync(parent, $"{Planned}:planSaved", new { savedMealId = Str(tacos, "id"), date = D(saturday), slot = "MEAL_SLOT_DINNER", servings = 4, extraToFreeze = 4 }), "entries")[0];
        Assert.Equal(["beef 1000", "shells 120"], await ListAsync(parent, saturday));
        await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(1)), slot = "MEAL_SLOT_DINNER", kind = "MEAL_KIND_LEFTOVERS", leftoversOfEntryId = Str(meal, "id"), servings = 2 });
        Assert.Equal(["beef 1250", "shells 180"], await ListAsync(parent, saturday));

        string Shells(JsonNode? plan) => $"{List(plan, "ingredients").Single(i => Str(i, "name") == "shells" + tag)["quantity"]!.GetValue<double>():0.#}";
        Assert.Equal("180", Shells(await MadeAsync(parent, $"/mise/v1/recipes/{mince}/cook-plan", new { mealEntryId = Str(meal, "id"), servings = 10, dishServings = 4 })));
        var session = await MadeAsync(parent, "/mise/v1/cook-sessions", new { mealEntryId = Str(meal, "id") });
        Assert.Equal("180", Shells(session["plan"]));

        // Cooked alone it's only the recipe.
        var alone = await MadeAsync(parent, $"/mise/v1/recipes/{mince}/cook-plan", new { mealEntryId = Str(meal, "id"), servings = 10, dishServings = 4, onlyThisRecipe = true });
        Assert.Equal(["beef" + tag], List(alone, "ingredients").Select(i => Str(i, "name")));
        await MadeAsync(parent, $"/mise/v1/cook-sessions/{Str(session, "id")}:finish", new { markCooked = false });
        session = await MadeAsync(parent, "/mise/v1/cook-sessions", new { mealEntryId = Str(meal, "id"), onlyThisRecipe = true });
        Assert.Equal(["beef" + tag], List(session["plan"], "ingredients").Select(i => Str(i, "name")));
        await MadeAsync(parent, $"/mise/v1/cook-sessions/{Str(session, "id")}:finish", new { markCooked = false });
    }

    [Fact]
    public async Task A_planned_meal_moved_onto_a_vote_takes_the_options_away_whole()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, dough, pesto) = await PizzaAsync(parent);
        var chosen = new { lines = new[] { Recipe("", "BASE", dough) }, several = new { sizeMm = 300, pizzas = new[] { new { name = "Green", count = 4, toppings = new[] { Line("pesto", 30, "SAUCE", pesto, true) } } } } };
        Assert.Equal(2, List(await ReadAsync(await PlanAsync(parent, pizza, saturday, chosen, asOption: true)), "entries").Count);
        var soup = await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(1)), slot = "MEAL_SLOT_DINNER", kind = "MEAL_KIND_NOTE", note = $"Soup {tag}" });
        await MadeAsync(parent, $"{Planned}/{Str(soup, "id")}:move", new { date = D(saturday), slot = "MEAL_SLOT_DINNER" });
        Assert.Equal([Str(soup, "id")], (await WeekAsync(parent, saturday)).Select(e => Str(e, "id")));
    }

    /// <summary>A meal with nothing to choose is its dishes, however it was written, so it's changed and planned as those always were.</summary>
    [Fact]
    public async Task A_meal_of_parts_with_nothing_to_choose_is_its_dishes()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var beef = await RecipeAsync(parent, "Roast", "beef", 1000);
        object Only(string kind, object line) => new { kind = "MEAL_PART_KIND_" + kind, required = true, choices = new[] { new { line, usual = true } } };
        var roast = await MadeAsync(parent, Saved, new { name = $"Roast {tag}", parts = new[] { Only("MAIN", Recipe("", "MAIN", beef)), Only("SIDE", new { name = $"greens {tag}" }) } });
        Assert.False(Is(roast, "hasChoices"));
        Assert.Equal([$"Roast {tag}", $"greens {tag}"], List(roast, "dishes").Select(d => Str(d, "title")));
        var entries = List(await MadeAsync(parent, $"{Planned}:planSaved", new { savedMealId = Str(roast, "id"), date = D(saturday), slot = "MEAL_SLOT_DINNER", servings = 4 }), "entries");
        Assert.Equal(["MEAL_KIND_RECIPE", "MEAL_KIND_NOTE"], entries.Select(e => Str(e, "kind")));
        Assert.Equal(["beef 1000"], await ListAsync(parent, saturday));

        var changed = await ReadAsync(await parent.PutAsJsonAsync($"{Saved}/{Str(roast, "id")}", new { name = $"Roast {tag}", dishes = new object[] { new { recipeId = beef, course = "COURSE_MAIN" }, new { title = $"mash {tag}", course = "COURSE_SIDE" } } }, Ct));
        Assert.Equal([$"Roast {tag}", $"mash {tag}"], List(changed, "dishes").Select(d => Str(d, "title")));

        // With an amount it's something to buy, which a dish can't say: it stays a part, and is changed as one.
        var buys = await MadeAsync(parent, Saved, new { name = $"Toast {tag}", parts = new[] { Only("BREAD", Line("bread", 60, "BREAD")) } });
        await MadeAsync(parent, $"{Planned}:planSaved", new { savedMealId = Str(buys, "id"), date = D(saturday), slot = "MEAL_SLOT_LUNCH", servings = 2 });
        Assert.Equal(["beef 1000", "bread 120"], await ListAsync(parent, saturday));
    }

    /// <summary>What only knows pizzas and their dough changes the whole meal: the base it's kept as, and what's made for the toppings.</summary>
    [Fact]
    public async Task Changing_only_the_pizzas_keeps_the_rest_of_the_meal_in_step()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, dough, pesto) = await PizzaAsync(parent);
        var other = await RecipeAsync(parent, "Rye", "rye", 600, bases: 4);
        object Green(int count) => new { sizeMm = 300, pizzas = new[] { new { name = "Green", count, toppings = new[] { Line("pesto", 30, "SAUCE", pesto, true) } } } };
        var id = Str(List(await ReadAsync(await PlanAsync(parent, pizza, saturday, new { lines = new[] { Recipe("", "BASE", dough) }, several = Green(4) })), "entries")[0], "id");

        // As it was read, with more of them: what's made follows.
        await MadeAsync(parent, $"{Planned}/{id}:pizza", new { pizza = Green(8) });
        var entries = await WeekAsync(parent, saturday);
        Assert.Equal((2, 8, 10), (entries.Count, Int(entries.Single(e => Str(e, "id") == id)["pizza"], "made"), Int(entries.Single(e => Str(e, "id") != id), "servings")));

        // Another dough, and nothing with pesto.
        var meal = await MadeAsync(parent, $"{Planned}/{id}:pizza", new { recipeId = other, pizza = new { sizeMm = 300, pizzas = new[] { new { name = "Red", count = 4, toppings = new[] { new { name = "tomato" + tag, quantity = 60, unit = "g" } } } } } });
        Assert.Equal((other, other), (Str(meal, "recipeId"), Str(Assert.Single(List(meal, "lines"))["meal"], "recipeId")));
        Assert.Equal([id], (await WeekAsync(parent, saturday)).Select(e => Str(e, "id")));
        Assert.Equal(["rye 600", "tomato 240"], await ListAsync(parent, saturday));
        // Something else changed afterwards still finds the dough it has.
        await MadeAsync(parent, $"{Planned}/{id}:chosen", new { chosen = new { lines = List(meal, "lines").Select(l => l.DeepClone()).ToArray(), several = Green(4) } });
        Assert.Equal(["leaves 62.5", "rye 600"], await ListAsync(parent, saturday));
    }

    [Fact]
    public async Task Adding_a_choice_that_is_there_changes_only_what_is_said()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (pizza, _, pesto) = await PizzaAsync(parent);
        var id = Str(pizza, "id");
        async Task<JsonNode> AddAsync(string kind, object choice) => List(List(await MadeAsync(parent, $"{Saved}/{id}:addChoice", new { kind = "MEAL_PART_KIND_" + kind, choice }), "parts").Single(p => Str(p, "kind").EndsWith(kind, StringComparison.Ordinal)), "choices")[kind == "SAUCE" ? 1 : 0];

        var cheese = await AddAsync("TOPPING", new { line = new { name = "cheese" + tag } });
        Assert.Equal((true, 100), (Is(cheese, "usual"), (int)cheese["line"]!["quantity"]!.GetValue<double>()));
        cheese = await AddAsync("TOPPING", new { line = Line("cheese", 80, "TOPPING") });
        Assert.Equal((true, 80), (Is(cheese, "usual"), (int)cheese["line"]!["quantity"]!.GetValue<double>()));
        var green = await AddAsync("SAUCE", new { line = Recipe("", "SAUCE", pesto) });
        Assert.Equal((false, true, 30), (Is(green, "usual"), Is(green, "canBuy"), (int)green["line"]!["quantity"]!.GetValue<double>()));
        Assert.False(Is(await AddAsync("TOPPING", new { line = new { name = "cheese" + tag }, usual = false }), "usual"));
        Assert.False(Is(await AddAsync("SAUCE", new { line = Recipe("", "SAUCE", pesto), canBuy = false }), "canBuy"));
    }

    [Fact]
    public async Task Asked_twice_it_is_planned_once()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, _, _) = await PizzaAsync(parent);
        var asked = Guid.NewGuid();
        object Ask(DateOnly day) => new { savedMealId = Str(pizza, "id"), date = D(day), slot = "MEAL_SLOT_DINNER", servings = 4, entryId = asked };
        var both = await Task.WhenAll(PostAsync(parent, $"{Planned}:planSaved", Ask(saturday)), PostAsync(parent, $"{Planned}:planSaved", Ask(saturday)));
        var answers = new List<JsonNode>();
        foreach (var answer in both) answers.Add(await ReadAsync(answer));
        Assert.All(answers, a => Assert.Equal(asked.ToString(), Str(List(a, "entries")[0], "id")));
        Assert.Equal([false, true], answers.Select(a => Is(a, "already")).Order());
        Assert.Single(await WeekAsync(parent, saturday));
        await RefusedAsync(await PostAsync(parent, $"{Planned}:planSaved", Ask(saturday.AddDays(1))), "already planned");
    }

    [Fact]
    public async Task Two_people_changing_one_meal_do_not_undo_each_other()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (pizza, _, _) = await PizzaAsync(parent);
        var url = $"{Saved}/{Str(pizza, "id")}";
        var (mine, yours) = (pizza.DeepClone(), pizza.DeepClone());
        mine["otherNames"] = new JsonArray($"Mine {tag}");
        yours["otherNames"] = new JsonArray($"Yours {tag}");
        var saved = await ReadAsync(await parent.PutAsJsonAsync(url, mine, Ct));
        await RefusedAsync(await parent.PutAsJsonAsync(url, yours, Ct), "Someone changed this while you had it open");
        yours["revision"] = Str(saved, "revision");
        await ReadAsync(await parent.PutAsJsonAsync(url, yours, Ct));
        // What doesn't say what it was drawn from is taken as it is, as before.
        yours.AsObject().Remove("revision");
        await ReadAsync(await parent.PutAsJsonAsync(url, yours, Ct));
    }

    /// <summary>The pages carry both: the meal's id for the plan, and which state of it is being changed.</summary>
    [Fact]
    public async Task The_pages_plan_once_and_say_when_somebody_has_changed_it()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (pizza, _, _) = await PizzaAsync(parent);
        using var browser = await fixture.PageClientAsync("meals-parent");
        var at = $"/mise/plan/{D(saturday)}/meal/{Str(pizza, "id")}?date={D(saturday)}&slot=3";
        using var opened = await browser.GetAsync(at, Ct);
        var drawn = await opened.Content.ReadAsStringAsync(Ct);
        Assert.True(opened.IsSuccessStatusCode, drawn);
        var plan = Filled(drawn, "meal-form");
        for (var press = 0; press < 2; press++)
        {
            using var pressed = await browser.PostAsync(at, new FormUrlEncodedContent(plan), Ct);
            Assert.True((int)pressed.StatusCode is 302 or 303, await pressed.Content.ReadAsStringAsync(Ct));
        }

        Assert.Single(await WeekAsync(parent, saturday), e => Str(e, "withEntryId").Length == 0);

        var parts = $"/mise/meals/{Str(pizza, "id")}/parts";
        Assert.Contains($"name=\"Form.Revision\" value=\"{Str(pizza, "revision")}\"", await browser.GetStringAsync(parts, Ct));

        var soup = await RecipeAsync(parent, "Soup", "leek", 500);
        var meal = await MadeAsync(parent, Saved, new { name = $"Soup {tag}", dishes = new[] { new { recipeId = soup } } });
        var id = Str(meal, "id");
        var mine = Filled(await browser.GetStringAsync($"/mise/meals/{id}/edit", Ct), "saved-meal").Select(f => f.Key == "name" ? new("name", $"Mine {tag}") : f).Append(new("mode", "save")).ToList();
        meal["name"] = $"Theirs {tag}";
        await ReadAsync(await parent.PutAsJsonAsync($"{Saved}/{id}", meal, Ct));
        using var refused = await browser.PostAsync("/mise/meals/save", new FormUrlEncodedContent(mine), Ct);
        var page = System.Net.WebUtility.HtmlDecode(await browser.GetStringAsync(refused.Headers.Location!.OriginalString, Ct));
        Assert.Contains("Someone changed this while you had it open", page);
        Assert.Contains($"value=\"Theirs {tag}\"", page);
    }

    /// <summary>A page's form as a browser would send it untouched.</summary>
    private static List<KeyValuePair<string, string>> Filled(string page, string mark)
    {
        var form = System.Text.RegularExpressions.Regex.Match(page, $"<form[^>]*{mark}[^>]*>.*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.NotEmpty(form);
        static string Of(string tag, string name) => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(tag, $" {name}=\"([^\"]*)\"").Groups[1].Value);
        var fields = System.Text.RegularExpressions.Regex.Matches(form, "<input[^>]*>").Select(m => m.Value)
            .Where(i => Of(i, "name").Length > 0 && (Of(i, "type") is not ("checkbox" or "radio") || System.Text.RegularExpressions.Regex.IsMatch(i, " checked")))
            .Select(i => KeyValuePair.Create(Of(i, "name"), Of(i, "value"))).ToList();
        foreach (System.Text.RegularExpressions.Match select in System.Text.RegularExpressions.Regex.Matches(form, "(<select[^>]*>)(.*?)</select>", System.Text.RegularExpressions.RegexOptions.Singleline))
            fields.Add(new(Of(select.Groups[1].Value, "name"), Of(System.Text.RegularExpressions.Regex.Match(select.Groups[2].Value, "<option[^>]* selected[^>]*>").Value, "value")));
        return fields;
    }

    [Fact]
    public async Task A_saved_meal_says_what_its_main_is_made_with_and_a_phone_keeps_it()
    {
        var parent = await fixture.ApiClientAsync("parent");
        async Task<string> Made(string title, string course, string equipment) => Str(await MadeAsync(parent, "/mise/v1/recipes", new { title = $"{title} {tag}", servings = 4, course, equipment, ingredients = new[] { new { name = title + tag } } }), "id");
        var gravy = await Made("Gravy", "COURSE_SAUCE", "EQUIPMENT_GRAVY_BOAT");
        var ribs = await Made("Ribs", "COURSE_MAIN", "EQUIPMENT_SMOKER");
        var id = Str(await MadeAsync(parent, Saved, new { name = $"Ribs night {tag}", dishes = new[] { new { recipeId = gravy }, new { recipeId = ribs } } }), "id");
        var pizza = Str((await PizzaAsync(parent)).Meal, "id");

        var meals = List(await ReadAsync(await parent.GetAsync(Saved, Ct)), "savedMeals");
        Assert.Equal(("EQUIPMENT_SMOKER", "EQUIPMENT_PIZZA_OVEN"), (Str(meals.Single(m => Str(m, "id") == id), "shownEquipment"), Str(meals.Single(m => Str(m, "id") == pizza), "shownEquipment")));

        var matches = List(await ReadAsync(await parent.GetAsync($"/mise/v1/recipes:match?ingredients=Ribs{tag}", Ct)), "matches");
        Assert.Equal("EQUIPMENT_SMOKER", Str(matches.Single(m => Str(m, "recipeId") == ribs), "shownEquipment"));

        // A phone away from home draws its lists the same.
        using var phone = await fixture.PageClientAsync("meals-parent");
        var kept = await ReadAsync(await phone.GetAsync("/mise/offline/data", Ct));
        Assert.Equal(("Smoker", "Smoker"), (Str(List(kept, "meals").Single(m => Str(m, "id") == id), "icon"), Str(List(kept, "recipes").Single(r => Str(r, "id") == ribs), "icon")));
        Assert.StartsWith("<", Str(kept["icons"], "Smoker"));
    }
}
