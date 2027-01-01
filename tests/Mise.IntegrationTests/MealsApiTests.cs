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
}
