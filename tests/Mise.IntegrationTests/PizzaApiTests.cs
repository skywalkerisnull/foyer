using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;

namespace Mise.IntegrationTests;

/// <summary>
/// Pizza as a meal (ADR-0016), over REST and through the assistant's tools' own calls. Every meal has typed servings: who's eating is shared by
/// every test in the household. Toppings and dough are named for the test, so nobody else buys them.
/// </summary>
[Collection(MiseCollection.Second)]
public class PizzaApiTests(MiseFixture fixture)
{
    private const string Planned = "/mise/v1/meal-entries", Saved = "/mise/v1/saved-pizzas";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int week;

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    // A Saturday with a week either side of its own.
    private static DateOnly FreshSaturday() => new DateOnly(2103, 1, 6).AddDays(21 * Interlocked.Increment(ref week));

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
    private static List<JsonNode> List(JsonNode? node, string name) => [.. (node?[name]?.AsArray() ?? []).Select(n => n!)];

    /// <summary>4 bases of 30 cm from 600 g of flour, made in 90 minutes, left 3 days, then divided into {count} and shaped to {size}, topped and baked.</summary>
    private async Task<string> DoughAsync(HttpClient who, string name = "Dough", bool waits = true, int bases = 4)
    {
        static object Fixed(string text, int minutes) => new { text, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes } };
        object[] make = [Fixed($"Mix the {{flour{tag}}} with water and knead it.", 90)];
        object[] wait = waits ? [new { text = "Leave it in the fridge.", timing = new { kind = "STEP_TIMING_KIND_LONG_WAIT", waitMinutes = 4320, shortestMinutes = 2880, waitPlace = "WAIT_PLACE_FRIDGE", partName = "Make the dough" } }] : [];
        object[] bake = [Fixed("Divide into {count} and stretch each to {size}.", 30), Fixed("Top and bake them.", 10)];
        return Str(await MadeAsync(who, "/mise/v1/recipes", new
        {
            title = $"{name} {tag}", servings = 4, bases, baseMm = bases == 0 ? 0 : 300, ingredients = new[] { new { name = $"flour{tag}", quantity = 600.0, unit = "g" } }, method = make.Concat(wait).Concat(bases == 0 ? [] : bake).ToArray(),
        }), "id");
    }

    private object Kind(string name, int count, int grams = 60) => new { name, count, toppings = new[] { new { name = $"{name.ToLowerInvariant()}{tag}", quantity = (double)grams, unit = "g" }, new { name = $"cheese{tag}", quantity = 100.0, unit = "g" } } };

    private static async Task<JsonNode> NightAsync(HttpClient who, DateOnly date, string dough, object pizza, string status = "MEAL_ENTRY_STATUS_PLANNED") =>
        await MadeAsync(who, Planned, new { date = D(date), slot = "MEAL_SLOT_DINNER", recipeId = dough, servings = 4, serveTime = "18:30", status, pizza });

    private static async Task<JsonNode> EntryAsync(HttpClient who, DateOnly day, string id) =>
        List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(day)}", Ct)), "entries").Single(e => Str(e, "id") == id);

    /// <summary>What a week's list has of the test's own, "flour 900 by 2103-…".</summary>
    private async Task<string[]> ListAsync(HttpClient who, DateOnly inWeek) =>
        [.. List(await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(inWeek)}/shopping-list", Ct)), "items").Where(i => Str(i, "name").EndsWith(tag, StringComparison.Ordinal)).Select(i =>
        {
            var amount = Assert.Single(List(i, "amounts"));
            var grams = amount["quantity"]!.GetValue<double>() * (Str(amount, "unit") == "kg" ? 1000 : 1);
            return $"{Str(i, "name")[..^tag.Length]} {grams:0.#}{(Str(i, "neededBy") is { Length: > 0 } by ? " by " + by : "")}";
        }).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Six_made_four_eaten_and_two_on_tuesday_are_bought_and_made_once()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent));
        var meal = await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Margherita", 4), Kind("Ham", 2) } });
        var id = Str(meal, "id");
        Assert.Equal(("Pizza", "MEAL_KIND_RECIPE"), (Str(meal, "recipeTitle"), Str(meal, "kind")));
        var pizza = meal["pizza"]!;
        Assert.Equal((300, 6, 4, 2, 0), (Int(pizza, "sizeMm"), Int(pizza, "made"), Int(pizza, "eatenTonight"), Int(pizza, "spare"), Int(pizza, "plannedLater")));

        // Six pizzas from a dough that makes four, and their own toppings: the cheese of both on one line. A Saturday's 3-day dough is Wednesday's.
        var wednesday = D(saturday.AddDays(-3));
        Assert.Equal([$"flour 900 by {wednesday}"], await ListAsync(parent, saturday.AddDays(-3)));
        Assert.Equal(["cheese 600", "ham 120", "margherita 240"], await ListAsync(parent, saturday));
        var part = Assert.Single(List(meal, "parts"));
        Assert.Equal((wednesday, "Make the dough", "Pizza"), (Str(part, "date"), Str(part, "name"), Str(part, "mealTitle")));

        await RefusedAsync(await PostAsync(parent, Planned, new { date = D(saturday.AddDays(3)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, leftoverPizzas = new[] { new { count = 3 } } }), "Only 2 pizzas left over.");
        var tuesday = await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(3)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, leftoverPizzas = new[] { new { name = "Ham", count = 2 } } });
        Assert.Equal(("MEAL_KIND_LEFTOVERS", "Ham", 2), (Str(tuesday, "kind"), Str(tuesday["leftoverPizzas"]![0], "name"), Int(tuesday["leftoverPizzas"]![0], "count")));

        // Bought and cooked as they were: the two are among the six.
        Assert.Equal([$"flour 900 by {wednesday}"], await ListAsync(parent, saturday.AddDays(-3)));
        Assert.Equal(["cheese 600", "ham 120", "margherita 240"], await ListAsync(parent, saturday));
        pizza = (await EntryAsync(parent, saturday, id))["pizza"]!;
        Assert.Equal((2, 0, 0), (Int(pizza, "plannedLater"), Int(pizza, "spare"), Int(pizza, "short")));
        Assert.Equal([4, 0], List(pizza, "pizzas").Select(p => Int(p, "left")));
        await RefusedAsync(await PostAsync(parent, Planned, new { date = D(saturday.AddDays(2)), slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = id }), "no pizza left over that isn't planned already");

        var plan = await MadeAsync(parent, $"/mise/v1/recipes/{dough}/cook-plan", new { mealEntryId = id, servings = 4 });
        Assert.Equal(1.5, plan["scale"]!.GetValue<double>(), 4);
        Assert.Equal(900, List(plan, "ingredients").Single(i => Str(i, "name") == $"flour{tag}")["quantity"]!.GetValue<double>(), 4);
        Assert.Equal([("Margherita", 4), ("Ham", 2)], List(plan, "pizzas").Select(p => (Str(p, "name"), Int(p, "count"))));
        Assert.Contains(List(plan, "steps"), s => Str(s, "pizzaStep") == "PIZZA_STEP_GET_READY");
        Assert.Contains(List(plan, "steps"), s => Str(s, "text").StartsWith("Divide into 6 and stretch each to 30 cm", StringComparison.Ordinal));
        // The dough by itself is read at its own four.
        var recipe = JsonNode.Parse(await parent.GetStringAsync($"/mise/v1/recipes/{dough}", Ct))!;
        Assert.Contains(List(recipe, "method"), s => Str(s, "shownText") == "Divide into 4 and stretch each to 30 cm.");
    }

    [Fact]
    public async Task A_pizza_night_goes_with_its_spares()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Ham", 6) } }), "id");
        var tuesday = Str(await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(3)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, leftoverPizzas = new[] { new { name = "Ham", count = 2 } } }), "id");
        await RefusedAsync(await parent.DeleteAsync($"{Planned}/{id}", Ct), "Tuesday's dinner is its leftovers.");

        await ReadAsync(await parent.DeleteAsync($"{Planned}/{id}?withLeftovers=true", Ct));

        var week = List(await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(saturday)}", Ct)), "entries").Select(e => Str(e, "id"));
        Assert.DoesNotContain(week, e => e == id || e == tuesday);
        // Nor is its dough waiting to be started three days before.
        Assert.Empty(await ListAsync(parent, saturday.AddDays(-3)));
    }

    [Fact]
    public async Task Making_fewer_than_are_planned_says_how_many_short_and_never_goes_below_nothing()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Ham", 6) } }), "id");
        await MadeAsync(parent, Planned, new { date = D(saturday.AddDays(3)), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = id, leftoverPizzas = new[] { new { count = 2 } } });

        var pizza = (await MadeAsync(parent, $"{Planned}/{id}:pizza", new { pizza = new { sizeMm = 300, pizzas = new[] { Kind("Ham", 4) } } }))["pizza"]!;
        Assert.Equal((4, 4, 2, 0, 2), (Int(pizza, "made"), Int(pizza, "eatenTonight"), Int(pizza, "plannedLater"), Int(pizza, "spare"), Int(pizza, "short")));
        Assert.Equal(["cheese 400", "flour 600", "ham 240"], await ListAsync(parent, saturday));

        // Two for that night makes it come right.
        pizza = (await MadeAsync(parent, $"{Planned}/{id}:pizza", new { pizza = new { sizeMm = 300, tonight = 2, pizzas = new[] { Kind("Ham", 4) } } }))["pizza"]!;
        Assert.Equal((2, 0, 0), (Int(pizza, "eatenTonight"), Int(pizza, "spare"), Int(pizza, "short")));
        await RefusedAsync(await PostAsync(parent, $"{Planned}/{id}:pizza", new { pizza = new { tonight = 5, pizzas = new[] { Kind("Ham", 4) } } }), "You can't eat 5 that night when 4 pizzas are made.");
    }

    [Fact]
    public async Task Another_dough_keeps_the_pizzas_and_works_out_its_own_early_part()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (quick, slow, plain) = (await DoughAsync(parent, "Quick", waits: false), await DoughAsync(parent, "Slow", bases: 2), await DoughAsync(parent, "Bread", bases: 0));
        var meal = await NightAsync(parent, saturday, quick, new { sizeMm = 230, pizzas = new[] { Kind("Ham", 3) } });
        Assert.Empty(List(meal, "parts"));
        Assert.Equal(["cheese 176.3", "flour 264.5", "ham 105.8"], await ListAsync(parent, saturday)); // 3 x 23² over 4 x 30², and 23² over 30²

        meal = await MadeAsync(parent, $"{Planned}/{Str(meal, "id")}:pizza", new { recipeId = slow, pizza = new { sizeMm = 300, pizzas = new[] { Kind("Ham", 3) } } });
        Assert.Equal((slow, "Pizza", "Ham"), (Str(meal, "recipeId"), Str(meal, "recipeTitle"), Str(meal["pizza"]!["pizzas"]![0], "name")));
        Assert.Equal(D(saturday.AddDays(-3)), Str(Assert.Single(List(meal, "parts")), "date"));
        Assert.Equal([$"flour 900 by {D(saturday.AddDays(-3))}"], await ListAsync(parent, saturday.AddDays(-3)));

        await RefusedAsync(await PostAsync(parent, $"{Planned}/{Str(meal, "id")}:pizza", new { recipeId = plain, pizza = new { pizzas = new[] { Kind("Ham", 1) } } }), "doesn't say what pizza bases it makes");
        await RefusedAsync(await PostAsync(parent, Planned, new { date = D(saturday), slot = "MEAL_SLOT_LUNCH", recipeId = plain, pizza = new { pizzas = new[] { Kind("Ham", 1) } } }), "doesn't say what pizza bases it makes");
        Assert.Equal([slow], List(await ReadAsync(await parent.GetAsync($"/mise/v1/recipes?doughs=true&query=Slow%20{tag}", Ct)), "recipes").Select(r => Str(r, "id")));
        Assert.Empty(List(await ReadAsync(await parent.GetAsync($"/mise/v1/recipes?doughs=true&query=Bread%20{tag}", Ct)), "recipes"));
    }

    [Fact]
    public async Task It_can_be_suggested_voted_for_and_chosen_and_only_who_plans_changes_it()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Ham", 4) } }, "MEAL_ENTRY_STATUS_CANDIDATE"), "id");
        Assert.Empty(await ListAsync(parent, saturday));
        await MadeAsync(child, $"{Planned}/{id}:vote", new { });
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(child, $"{Planned}/{id}:pizza", new { pizza = new { pizzas = new[] { Kind("Ham", 2) } } })).StatusCode);
        var chosen = await MadeAsync(parent, $"{Planned}/{id}:choose", new { });
        Assert.Equal(4, Int(chosen["pizza"], "made"));
        Assert.Equal(["cheese 400", "flour 600", "ham 240"], await ListAsync(parent, saturday));
    }

    [Fact]
    public async Task What_someone_cant_have_is_said_of_a_topping_whoever_the_dough_is_safe_for()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var person = await MadeAsync(parent, "/mise/v1/people", new { name = $"Guest {tag}", role = "HOUSEHOLD_ROLE_CHILD", portion = 1.0, allergies = new[] { $"ham{tag}" } });
        try
        {
            var meal = await MadeAsync(parent, Planned, new { date = D(saturday), slot = "MEAL_SLOT_DINNER", recipeId = dough, eaterIds = new[] { Str(person, "id") }, pizza = new { pizzas = new[] { Kind("Ham", 1) } } });
            Assert.Contains(List(meal, "warnings"), w => Str(w, "personId") == Str(person, "id"));
        }
        finally
        {
            await parent.DeleteAsync($"/mise/v1/people/{Str(person, "id")}", CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_cook_has_the_pizzas_to_make_and_follows_a_change_of_mind()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Ham", 4) } }), "id");
        var session = await MadeAsync(parent, "/mise/v1/cook-sessions", new { recipeId = dough, mealEntryId = id, servings = 4 });
        var cook = Str(session, "id");
        Assert.Equal(("Pizza", 4), (Str(session, "title"), Int(session["plan"]!["pizzas"]![0], "count")));

        await MadeAsync(parent, $"{Planned}/{id}:pizza", new { pizza = new { pizzas = new[] { Kind("Ham", 2), Kind("Corn", 3) } } });
        var plan = (await ReadAsync(await parent.GetAsync($"/mise/v1/cook-sessions/{cook}", Ct)))["plan"];
        Assert.Equal([("Ham", 2), ("Corn", 3)], List(plan, "pizzas").Select(p => (Str(p, "name"), Int(p, "count"))));
        Assert.Equal(1.25, plan!["scale"]!.GetValue<double>(), 4);
        // Its dough is on the bench by now.
        await RefusedAsync(await PostAsync(parent, $"{Planned}/{id}:pizza", new { recipeId = await DoughAsync(parent, "Other", waits: false), pizza = new { pizzas = new[] { Kind("Ham", 2) } } }), "being made already");
        await MadeAsync(parent, $"/mise/v1/cook-sessions/{cook}:finish", new { });
    }

    [Fact]
    public async Task Pizzas_are_kept_by_name_and_removing_one_leaves_the_plan_alone()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var name = $"House {tag}";
        var saved = await MadeAsync(parent, Saved, Kept(name));
        Assert.Equal(300, Int(saved, "writtenMm"));
        await RefusedAsync(await PostAsync(parent, Saved, Kept(name.ToUpperInvariant())), "already");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(child, Saved, Kept(name + " 2"))).StatusCode);
        Assert.Contains(List(await ReadAsync(await child.GetAsync(Saved, Ct)), "savedPizzas"), p => Str(p, "id") == Str(saved, "id"));

        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind(name, 1) } }), "id");
        var changed = await ReadAsync(await parent.PutAsJsonAsync($"{Saved}/{Str(saved, "id")}", new { name, toppings = new[] { new { name = "corn" } } }, Ct));
        Assert.Equal("corn", Str(Assert.Single(List(changed, "toppings")), "name"));
        (await parent.DeleteAsync($"{Saved}/{Str(saved, "id")}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(2, List((await EntryAsync(parent, saturday, id))["pizza"]!["pizzas"]![0], "toppings").Count);

        // Ours, once each: a second time there's nothing new.
        var starters = List(await ReadAsync(await parent.GetAsync("/mise/v1/starter-pizzas", Ct)), "starters");
        var first = Str(starters[0], "starterId");
        await MadeAsync(parent, "/mise/v1/starter-pizzas:add", new { starterIds = new[] { first } });
        Assert.Empty(List(await MadeAsync(parent, "/mise/v1/starter-pizzas:add", new { starterIds = new[] { first } }), "savedPizzas"));
        await RefusedAsync(await PostAsync(parent, "/mise/v1/starter-pizzas:add", new { starterIds = new[] { first, "nonsense" } }), "One of those isn't a pizza that comes with Mise.");

        static object Kept(string name) => new { name, toppings = new[] { new { name = "ham", quantity = 60.0, unit = "g" } } };
    }

    [Fact]
    public async Task What_was_left_over_is_frozen_as_pizzas_and_counted()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (saturday, dough) = (FreshSaturday(), await DoughAsync(parent, waits: false));
        var id = Str(await NightAsync(parent, saturday, dough, new { pizzas = new[] { Kind("Ham", 6) } }), "id");
        await RefusedAsync(await PostAsync(parent, $"{Planned}/{id}:cook", new { extraToFreeze = 3 }), "Only 2 pizzas left over.");
        await MadeAsync(parent, $"{Planned}/{id}:cook", new { extraToFreeze = 2 });
        Assert.Equal(0, Int((await EntryAsync(parent, saturday, id))["pizza"], "spare"));
    }
}
