using Microsoft.Extensions.DependencyInjection;
using System.Text.RegularExpressions;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Mise.IntegrationTests;

/// <summary>The MCP server (ADR-0008), driven by the SDK's own client with real tokens.</summary>
[Collection(MiseCollection.Third)]
public class McpTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private readonly HashSet<McpClient> children = [];

    private async Task<McpClient> ConnectAsync(string role)
    {
        var client = await McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            await fixture.AssistantAsync(role), ownsHttpClient: true), cancellationToken: Ct);
        if (role == "child") children.Add(client);
        return client;
    }

    private async Task<(bool Failed, string Text)> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        var values = arguments?.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(arguments));
        var result = await client.CallToolAsync(tool, values, cancellationToken: Ct);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        if (!text.StartsWith("Held:", StringComparison.Ordinal)) return (result.IsError == true, text);
        // One that asks first: say yes, as the person would.
        using var person = await fixture.ApiClientAsync(children.Contains(client) ? "child" : "parent");
        foreach (var ask in JsonNode.Parse(await person.GetStringAsync("/v1/assistant-asks", Ct))!["asks"]!.AsArray())
        {
            Assert.DoesNotContain("any more", (string)ask!["says"]!, StringComparison.Ordinal);
            (await person.PostAsync($"/v1/assistant-asks/{ask["id"]}:answer", new StringContent("{\"yes\":true}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();
        }

        return await CallAsync(client, "check_on_call", new { callId = Regex.Match(text, "callId \"([^\"]+)\"").Groups[1].Value });
    }

    private async Task<JsonNode> ReadAsync(McpClient client, string tool, object? arguments = null)
    {
        var (failed, text) = await CallAsync(client, tool, arguments);
        Assert.False(failed, $"{tool}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Without_a_token_it_says_where_to_sign_in_and_nothing_else()
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var refused = await client.PostAsync("/mcp", new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        var challenge = refused.Headers.WwwAuthenticate.ToString();
        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", challenge);

        var metadata = JsonNode.Parse(await client.GetStringAsync("/.well-known/oauth-protected-resource/mcp", Ct))!;
        Assert.Equal(fixture.Issuer, (string)metadata["authorization_servers"]![0]!);
        Assert.Equal("http://localhost/mcp", (string)metadata["resource"]!);
    }

    [Fact]
    public async Task A_signed_in_browser_or_someone_outside_the_household_gets_nowhere()
    {
        var browser = await fixture.PageClientAsync("Mcp" + Tag());
        using var body = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/mcp", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fixture.ApiClientAsync("nobody")).PostAsync("/mcp", body, Ct)).StatusCode);
    }

    [Fact]
    public async Task Every_tool_says_what_it_does_and_whether_it_changes_anything()
    {
        await using var client = await ConnectAsync("parent");
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        Assert.True(tools.Count >= 35, $"{tools.Count} tools");
        Assert.All(tools, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description), t.Name);
            Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint == true || t.ProtocolTool.Annotations?.DestructiveHint is not null, t.Name);
            Assert.Matches("^[a-z_]+$", t.Name);
        });
        Assert.Contains("allergy", client.ServerInstructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Everything_the_api_does_has_a_tool()
    {
        var rpcs = typeof(Mise.Contracts.Plans.V1.PlansReflection).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal) && t.Namespace!.StartsWith("Mise.Contracts", StringComparison.Ordinal))
            .Select(t => (Google.Protobuf.Reflection.FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!)
            .SelectMany(f => f.Services).SelectMany(s => s.Methods).Select(m => m.Name).Order().ToList();
        // Read by name: the attribute is internal to the server.
        var covered = typeof(Mise.Server.MiseModule).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes(false))
            .Where(a => a.GetType().Name == "RpcAttribute").SelectMany(a => (IReadOnlyList<string>)a.GetType().GetProperty("Names")!.GetValue(a)!).Distinct().Order().ToList();
        // Changing the day weeks start on is a setting, and no assistant changes those.
        // And what's asked of a model while cooking is asked by a person, about food they can see: a model asking a model would go round, and IModels refuses it (ADR-0012).
        // For the same reason only a person has notes turned into changes (ADR-0020). An assistant can read the notes itself, and answer what was suggested.
        // A photo of a recipe is taken by a person, and no picture is ever given to a model (ADR-0015).
        Assert.Equal(new[] { "AddRecipePhoto", "GetRecipePhotoFile", "ChangeWeekStart", "PreviewWeekStart", "AddCookPhoto", "AnswerCookDraft", "AskCookHelp", "DeleteCookPhoto", "GetCookHelp", "GetCookHelpOffer", "GetCookPhotoFile", "PreviewCookQuestion", "SuggestRecipeChanges" }.Order(), rpcs.Except(covered));
        Assert.Empty(covered.Except(rpcs));
    }

    [Fact]
    public async Task A_meal_is_mixed_and_matched_then_cooked_together()
    {
        await using var client = await ConnectAsync("parent");
        async Task<string> Recipe(string name, object? more = null) => (string)(await ReadAsync(client, "create_recipe",
            new { title = $"{name} {Tag()}", servings = 4, ingredients = new[] { "1 onion" }, steps = new object[] { new { text = "Cook it.", minutes = 10 } }, servedAs = more }))["id"]!;
        var (beef, mash) = (await Recipe("Beef", "Main"), await Recipe("Mash"));
        var main = (string)(await ReadAsync(client, "plan_meal", new { date = "2061-04-06", meal = "Dinner", recipeId = beef, servings = 4 }))["id"]!;
        var side = await ReadAsync(client, "plan_meal", new { date = "", meal = "Dinner", recipeId = mash, servedWithMealId = main, servedAs = "Side" });
        Assert.Equal(("2061-04-06", main, "COURSE_SIDE"), ((string)side["date"]!, (string)side["withEntryId"]!, (string)side["course"]!));
        var greens = await ReadAsync(client, "plan_meal", new { date = "", meal = "Dinner", somethingSimple = "Steamed greens", servedWithMealId = main });
        Assert.Equal("Steamed greens", (string)greens["recipeTitle"]!);

        var kept = (string)(await ReadAsync(client, "save_meal", new { name = "Roast " + Tag(), dishes = new object[] { new { recipeId = beef }, new { simple = "Greens", servedAs = "Side" } } }))["id"]!;
        Assert.Equal(2, (await ReadAsync(client, "plan_saved_meal", new { savedMealId = kept, date = "2061-05-04", meal = "Supper" }))["meals"]!.AsArray().Count);
        Assert.False((await CallAsync(client, "delete_saved_meal", new { savedMealId = kept })).Failed);

        var cook = (string)(await ReadAsync(client, "start_cooking", new { mealId = main }))["id"]!;
        await ReadAsync(client, "claim_cook_step", new { cookId = cook, step = 1 });
        var timer = (string)(await ReadAsync(client, "start_cook_timer", new { cookId = cook, step = 1 }))["timers"]![0]!["id"]!;
        await ReadAsync(client, "change_cook_timer", new { cookId = cook, timerId = timer, change = "Stop" });
        await ReadAsync(client, "complete_cook_step", new { cookId = cook, step = 1 });
        Assert.Contains((await ReadAsync(client, "list_cooking"))["cooks"]!.AsArray(), c => (string)c!["id"]! == cook);
        await ReadAsync(client, "finish_cooking", new { cookId = cook, markHad = true });
        var entries = (await ReadAsync(client, "get_week", new { date = "2061-04-06" }))["week"]!["entries"]!.AsArray();
        Assert.Equal(3, entries.Count(e => (bool)e!["cooked"]!));
    }

    [Fact]
    public async Task What_to_change_next_time_is_noted_and_what_a_cook_said_is_made_and_put_back()
    {
        await using var client = await ConnectAsync("parent");
        var recipe = (string)(await ReadAsync(client, "create_recipe", new { title = "Stew " + Tag(), servings = 4, ingredients = new[] { "1 tsp salt" }, steps = new object[] { new { text = "Simmer it.", minutes = 40 } } }))["id"]!;
        var cook = (string)(await ReadAsync(client, "start_cooking", new { recipeId = recipe }))["id"]!;
        var timer = (string)(await ReadAsync(client, "start_cook_timer", new { cookId = cook, step = 1 }))["timers"]![0]!["id"]!;
        Assert.Equal(600, (int)(await ReadAsync(client, "change_cook_timer", new { cookId = cook, timerId = timer, change = "MoreTime", minutes = 10 }))["timers"]![0]!["addedSeconds"]!);
        await ReadAsync(client, "finish_cooking", new { cookId = cook, note = "Too salty" });
        await ReadAsync(client, "add_recipe_note", new { recipeId = recipe, text = "More pepper", cookId = cook });

        var known = await ReadAsync(client, "list_recipe_notes", new { recipeId = recipe });
        Assert.Equal(["More pepper", "Too salty"], known["notes"]!.AsArray().Select(n => (string)n!["text"]!));
        var changes = (string)known["waiting"]!.AsArray().Single()!["id"]!;
        Assert.Equal(50, (int)(await ReadAsync(client, "get_recipe_changes", new { changesId = changes }))["changes"]![0]!["afterMinutes"]!);
        async Task<int> MinutesAsync() => (int)(await ReadAsync(client, "get_recipe", new { recipeId = recipe }))["recipe"]!["method"]![0]!["timing"]!["minutes"]!;
        await ReadAsync(client, "answer_recipe_changes", new { changesId = changes, numbers = new[] { 1 } });
        Assert.Equal(50, await MinutesAsync());
        await ReadAsync(client, "put_back_recipe_changes", new { changesId = changes });
        Assert.Equal(40, await MinutesAsync());
        var cleared = await CallAsync(client, "clear_recipe_note", new { recipeId = recipe, noteId = (string)known["notes"]![0]!["id"]! });
        Assert.False(cleared.Failed, cleared.Text);
        Assert.Single((await ReadAsync(client, "list_recipe_notes", new { recipeId = recipe }))["notes"]!.AsArray());
    }

    [Fact]
    public async Task A_pizza_night_is_planned_changed_and_its_leftovers_kept_for_another_day()
    {
        await using var client = await ConnectAsync("parent");
        var (dough, name) = ((string)(await ReadAsync(client, "create_recipe", new
        {
            title = "Dough " + Tag(), servings = 4, ingredients = new[] { "600 g flour" }, steps = new[] { new { text = "Stretch each to {size}." } }, pizzaBases = 4, pizzaBaseCm = 30,
        }))["id"]!, "House " + Tag());
        var kept = (string)(await ReadAsync(client, "save_pizza", new { name, toppings = new[] { "80 g passata", "100 g mozzarella" } }))["id"]!;
        // A saved one is taken by its name; one of its own is written out.
        var meal = await ReadAsync(client, "plan_pizza", new { date = "2061-06-04", meal = "Dinner", doughRecipeId = dough, sizeCm = 30, eatenThatNight = 4, pizzas = new object[] { new { name, count = 4 }, new { name = "Corn", count = 2, toppings = new[] { "50 g corn" } } } });
        var id = (string)meal["id"]!;
        Assert.Equal((6, 2, 2), ((int)meal["pizza"]!["made"]!, (int)meal["pizza"]!["spare"]!, meal["pizza"]!["pizzas"]![0]!["toppings"]!.AsArray().Count));
        await ReadAsync(client, "plan_leftover_pizza", new { mealId = id, date = "2061-06-06", count = 2, name = "Corn", meal = "Lunch" });
        // Fewer, said without the toppings again: they stay as they were, and it says what that leaves short.
        var changed = await ReadAsync(client, "change_pizza_meal", new { mealId = id, pizzas = new object[] { new { name = "Corn", count = 4 } } });
        Assert.Equal((4, 2, "corn", 4), ((int)changed["pizza"]!["made"]!, (int)changed["pizza"]!["short"]!, (string)changed["pizza"]!["pizzas"]![0]!["toppings"]![0]!["name"]!, (int)changed["pizza"]!["tonight"]!));
        await ReadAsync(client, "update_saved_pizza", new { savedPizzaId = kept, toppings = new[] { "1 onion" } });
        var gone = await CallAsync(client, "remove_saved_pizza", new { savedPizzaId = kept });
        Assert.False(gone.Failed, gone.ToString());
        // A kind of another meal is kept, found and taken off with it, and one of the meal's own choices comes with its part.
        using var parent = await fixture.ApiClientAsync("parent");
        var saved = await parent.PostAsync("/mise/v1/saved-meals", new StringContent($$$"""
            {"name":"Burgers {{{Tag()}}}","several":{"count":4},"parts":[{"kind":"MEAL_PART_KIND_FILLING","pickMany":true,"choices":[{"line":{"name":"cheddar","quantity":1,"unit":"slices"},"usual":true},{"line":{"name":"onion"}}]}]}
            """, Encoding.UTF8, "application/json"), Ct);
        var text = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.IsSuccessStatusCode, text);
        var burgers = (string)JsonNode.Parse(text)!["id"]!;
        var cheese = await ReadAsync(client, "save_pizza", new { name = "Cheesy", toppings = new[] { "2 slices cheddar" }, savedMealId = burgers });
        Assert.Equal("MEAL_PART_KIND_FILLING", (string)cheese["toppings"]![0]!["meal"]!["part"]!);
        Assert.Single((await ReadAsync(client, "list_saved_pizzas", new { savedMealId = burgers }))["savedPizzas"]!.AsArray());
        gone = await CallAsync(client, "remove_saved_pizza", new { savedPizzaId = (string)cheese["id"]! });
        Assert.False(gone.Failed, gone.ToString());
        await ReadAsync(client, "add_starter_pizzas", new { starterIds = new[] { "margherita" } });
        Assert.True((await CallAsync(client, "plan_pizza", new { date = "2061-06-05", meal = "Dinner", doughRecipeId = dough, sizeCm = 300, pizzas = new object[] { new { name = "Corn", count = 1, toppings = new[] { "corn" } } } })).Failed);
    }

    [Fact]
    public async Task People_and_roasting_guides_are_kept_up()
    {
        await using var client = await ConnectAsync("parent");
        Assert.NotNull((await ReadAsync(client, "who_am_i"))["name"]);
        var person = await ReadAsync(client, "add_person", new { name = "M" + Tag(), isChild = true, allergies = new[] { "peanuts" } });
        Assert.Equal(0.75, (double)person["portion"]!);
        var changed = await ReadAsync(client, "update_person", new { personId = (string)person["id"]!, dislikes = new[] { "mushrooms" } });
        Assert.Equal(("peanuts", "mushrooms"), ((string)changed["allergies"]![0]!, (string)changed["dislikes"]![0]!));
        Assert.False((await CallAsync(client, "remove_person", new { personId = (string)person["id"]! })).Failed);

        var guide = await ReadAsync(client, "add_roast_guide", new { name = "Test " + Tag(), ovenC = 180, restMinutes = 15, timings = new[] { new { doneness = "Medium", minutesPerKg = 40, coreC = 65 } } });
        var id = (string)guide["id"]!;
        Assert.Equal(20, (int)(await ReadAsync(client, "update_roast_guide", new { guideId = id, restMinutes = 20 }))["restMinutes"]!);
        await ReadAsync(client, "time_a_roast", new { guideId = id, weightGrams = 1500, doneness = "Medium" });
        Assert.False((await CallAsync(client, "remove_roast_guide", new { guideId = id })).Failed);
    }

    [Fact]
    public async Task A_recipe_is_added_planned_shopped_for_and_had()
    {
        await using var client = await ConnectAsync("parent");
        var (title, mince) = ($"Mcp pie {Tag()}", $"mince{Tag()}");
        var recipe = await ReadAsync(client, "create_recipe", new { title, servings = 4, ingredients = new[] { $"500 g {mince}", "1 onion, diced" }, steps = new object[] { new { text = "Brown it.", minutes = 10 }, new { text = "Bake it." } } });
        var id = (string)recipe["id"]!;
        Assert.Contains((await ReadAsync(client, "search_recipes", new { query = title }))["recipes"]!.AsArray(), r => (string)r!["id"]! == id);

        // Only what's given changes.
        var updated = await ReadAsync(client, "update_recipe", new { recipeId = id, servings = 2 });
        Assert.Equal((2, 2, 10), ((int)updated["servings"]!, updated["ingredients"]!.AsArray().Count, (int)updated["method"]![0]!["timing"]!["minutes"]!));

        const string Date = "2021-03-09";
        // Which meal needn't be said: it's the one their new meals start as.
        var unsaid = await ReadAsync(client, "plan_meal", new { date = "2021-03-10", recipeId = id });
        Assert.Equal("MEAL_SLOT_DINNER", (string)unsaid["slot"]!);
        await CallAsync(client, "remove_meal", new { mealId = (string)unsaid["id"]! });
        // One with leftovers says so, and goes with them when that's asked for.
        var first = (string)(await ReadAsync(client, "plan_meal", new { date = "2021-03-10", recipeId = id }))["id"]!;
        await ReadAsync(client, "plan_meal", new { date = "2021-03-11", leftoversOfMealId = first });
        var (failed, why) = await CallAsync(client, "remove_meal", new { mealId = first });
        Assert.True(failed);
        Assert.Contains("Thursday's dinner is its leftovers.", why);
        Assert.False((await CallAsync(client, "remove_meal", new { mealId = first, withLeftovers = true })).Failed);
        Assert.DoesNotContain(title, (await ReadAsync(client, "get_week", new { date = Date })).ToJsonString());
        var meal = await ReadAsync(client, "plan_meal", new { date = Date, meal = "Dinner", recipeId = id, servings = 4, extraToFreeze = 2 });
        var mealId = (string)meal["id"]!;
        Assert.Equal("MEAL_SLOT_DINNER", (string)meal["slot"]!);
        Assert.Contains((await ReadAsync(client, "get_week", new { date = Date }))["week"]!["entries"]!.AsArray(), e => (string)e!["id"]! == mealId);

        var item = (await ReadAsync(client, "get_shopping_list", new { date = Date }))["items"]!.AsArray().Single(i => ((string)i!["name"]!).Contains(mince))!;
        Assert.Equal(1.5, (double)item["amounts"]![0]!["quantity"]!); // 500 g for 2, 6 portions
        Assert.Equal((false, "Ticked."), await CallAsync(client, "check_shopping_items", new { keys = new[] { (string)item["key"]! }, date = Date }));
        Assert.True((bool)(await ReadAsync(client, "get_shopping_list", new { date = Date }))["items"]!.AsArray().Single(i => ((string)i!["name"]!).Contains(mince))!["checked"]!);

        await ReadAsync(client, "mark_meal_had", new { mealId });
        var batch = (await ReadAsync(client, "list_freezer"))["batches"]!.AsArray().Single(b => (string)b!["name"]! == title)!;
        Assert.Equal(2, (int)batch["portions"]!);
        await ReadAsync(client, "update_freezer_batch", new { batchId = (string)batch["id"]!, portions = 1 });
        Assert.Equal(1, (int)(await ReadAsync(client, "list_freezer"))["batches"]!.AsArray().Single(b => (string)b!["name"]! == title)!["portions"]!);
    }

    [Fact]
    public async Task A_second_measure_and_a_steps_amounts_are_kept_whichever_way_the_step_is_given_back()
    {
        await using var client = await ConnectAsync("parent");
        var made = await ReadAsync(client, "create_recipe", new { title = $"Loaf {Guid.NewGuid():N}", servings = 2, ingredients = new[] { "500 g flour (4 cups)" }, steps = new[] { new { text = "Whisk the {flour}.", minutes = 5 } } });
        var id = (string)made["id"]!;

        var recipe = await ReadAsync(client, "get_recipe", new { recipeId = id });
        Assert.Contains("\"secondQuantity\"", recipe.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("Whisk the 500 g (4 cups) flour.", System.Text.RegularExpressions.Regex.Unescape(recipe.ToJsonString()), StringComparison.Ordinal);

        // As it was read out: it's still the flour by name.
        await ReadAsync(client, "update_recipe", new { recipeId = id, steps = new[] { new { text = "Whisk the 500 g (4 cups) flour.", minutes = 5 }, new { text = "Bake.", minutes = 0 } } });
        var after = (await ReadAsync(client, "get_recipe", new { recipeId = id })).ToJsonString();
        Assert.Contains("Whisk the {flour}.", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusals_are_said_in_words_the_assistant_can_act_on()
    {
        await using var parent = await ConnectAsync("parent");
        await using var child = await ConnectAsync("child");
        Assert.Equal((true, "They can't do that in Foyer. An adult can let them, on their page under People."), await CallAsync(child, "create_recipe", new { title = "No", servings = 2, ingredients = new[] { "1 egg" }, steps = Array.Empty<object>() }));
        Assert.NotNull((await ReadAsync(child, "get_household"))["today"]);

        var (failed, text) = await CallAsync(parent, "plan_meal", new { date = "soon", meal = "Dinner", recipeId = Guid.NewGuid().ToString() });
        Assert.True(failed);
        Assert.Contains("date", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
        Assert.StartsWith("Not found", (await CallAsync(parent, "get_recipe", new { recipeId = Guid.NewGuid().ToString() })).Text);
    }

    [Fact]
    public async Task Every_look_only_tool_answers()
    {
        await using var client = await ConnectAsync("parent");
        foreach (var tool in new[] { "get_household", "get_week", "get_shopping_list", "search_recipes", "list_pantry", "list_freezer", "get_shop_today", "list_products", "list_roast_guides", "list_kitchen_timers", "list_takeaway_places", "list_saved_pizzas", "list_starter_pizzas", "list_saved_meals", "list_starter_meals" })
        {
            await ReadAsync(client, tool);
        }

        var pantry = await ReadAsync(client, "add_pantry_item", new { name = "rice" + Tag(), place = "Fridge" });
        Assert.Equal("PANTRY_LOCATION_FRIDGE", (string)pantry["location"]!);
        Assert.False((await CallAsync(client, "remove_pantry_item", new { itemId = (string)pantry["id"]! })).Failed);
        var timer = await ReadAsync(client, "start_kitchen_timer", new { label = "Pasta", minutes = 2.5 });
        Assert.Equal(150, (int)timer["durationSeconds"]!);
        await ReadAsync(client, "dismiss_kitchen_timer", new { timerId = (string)timer["id"]! });
    }

    [Fact]
    public async Task A_meal_with_parts_is_kept_planned_by_what_is_chosen_changed_and_joined()
    {
        await using var client = await ConnectAsync("parent");
        var tag = Tag();
        var chili = (string)(await ReadAsync(client, "create_recipe", new { title = "Chilli " + tag, servings = 4, ingredients = new[] { "500 g beans" + tag }, steps = new object[] { new { text = "Simmer." } } }))["id"]!;
        var tacos = await ReadAsync(client, "save_meal", new
        {
            name = "Tacos " + tag, otherNames = new[] { "Wraps " + tag },
            parts = new object[]
            {
                new { part = "BreadOrWrap", required = true, choices = new object[] { new { item = "2 tortillas" + tag, usual = true } } },
                new { part = "Main", choices = new object[] { new { item = "100 g mince" + tag, usual = true }, new { recipeId = chili } } },
                new { part = "Topping", choices = new object[] { new { item = "30 g cheese" + tag, usual = true } } },
            },
        });
        var id = (string)tacos["id"]!;
        await ReadAsync(client, "add_meal_choice", new { savedMealId = id, part = "Topping", choice = new { item = "20 g corn" + tag } });
        Assert.Equal(id, (string)Assert.Single((await ReadAsync(client, "list_saved_meals", new { query = "wraps " + tag }))["savedMeals"]!.AsArray())!["id"]!);

        var planned = (await ReadAsync(client, "plan_saved_meal", new { savedMealId = id, date = "2112-03-07", meal = "Dinner", servings = 4, choices = new object[] { new { part = "BreadOrWrap", item = "tortillas" + tag }, new { part = "Main", recipeId = chili }, new { part = "Topping", item = "50 g corn" + tag } } }))["meals"]!.AsArray();
        Assert.Equal((chili, 2), ((string)planned[0]!["recipeId"]!, planned[0]!["lines"]!.AsArray().Count(l => (string?)l!["meal"]?["recipeId"] is null or "")));
        Assert.Contains("corn" + tag, (await CallAsync(client, "get_shopping_list", new { date = "2112-03-07" })).Text);
        var changed = (await ReadAsync(client, "change_meal_choices", new { mealId = (string)planned[0]!["id"]!, choices = new object[] { new { part = "BreadOrWrap", item = "tortillas" + tag }, new { part = "Main", item = "mince" + tag } } }))["meals"]!.AsArray();
        Assert.True(string.IsNullOrEmpty((string?)changed[0]!["recipeId"]));

        // A meal made one each: a ready-made kind isn't known, so its choices are asked for.
        var burgers = (string)(await ReadAsync(client, "save_meal", new { name = "Burgers " + tag, makes = 3, oneIs = "burger", parts = new object[] { new { part = "Filling", choices = new object[] { new { item = "1 patty" + tag, usual = true } } } } }))["id"]!;
        Assert.StartsWith("Plain isn't a ready-made kind", (await CallAsync(client, "plan_saved_meal", new { savedMealId = burgers, date = "2112-03-08", each = new object[] { new { name = "Plain", count = 2 } } })).Text);
        var made = (await ReadAsync(client, "plan_saved_meal", new { savedMealId = burgers, date = "2112-03-08", servings = 2, each = new object[] { new { name = "Plain", count = 2, choices = new object[] { new { part = "Filling", item = "patty" + tag } } } } }))["meals"]!.AsArray();
        Assert.Equal(2, (int)made[0]!["pizza"]!["pizzas"]![0]!["count"]!);

        // How many are for that night stays when what's in them changes.
        var (http, both) = (await fixture.ApiClientAsync("parent"), (string)made[0]!["id"]!);
        (await http.PostAsJsonAsync($"/mise/v1/meal-entries/{both}:chosen", new { chosen = new { several = new { tonight = 1, pizzas = new[] { new { name = "Plain", count = 2, toppings = new[] { new { name = "patty" + tag, quantity = 1, meal = new { part = "MEAL_PART_KIND_FILLING" } } } } } } } }, Ct)).EnsureSuccessStatusCode();
        made = (await ReadAsync(client, "change_meal_choices", new { mealId = both, each = new object[] { new { name = "Plain", count = 2, choices = new object[] { new { part = "Filling", item = "2 patty" + tag } } } } }))["meals"]!.AsArray();
        Assert.Equal(1, (int?)made[0]!["pizza"]!["tonight"]);

        // One the home usually buys is still bought unless it's said, and a recipe that's nobody's choice is made.
        await ReadAsync(client, "add_meal_choice", new { savedMealId = id, part = "Sauce", choice = new { recipeId = chili, canBuy = true } });
        var bought = JsonNode.Parse(await http.GetStringAsync($"/mise/v1/saved-meals?query=Tacos%20{tag}", Ct))!["savedMeals"]![0]!;
        bought["parts"]!.AsArray().Single(p => (string?)p!["kind"] == "MEAL_PART_KIND_SAUCE")!["choices"]![0]!["line"]!["meal"]!["make"] = false;
        (await http.PutAsJsonAsync($"/mise/v1/saved-meals/{id}", bought, Ct)).EnsureSuccessStatusCode();
        async Task<bool> MadeAsync(object choice) => ((await ReadAsync(client, "plan_saved_meal", new { savedMealId = id, date = "2112-03-09", servings = 4, choices = new[] { new { part = "BreadOrWrap", item = "tortillas" + tag }, choice } }))["meals"]!.AsArray()).Count(m => (string?)m!["recipeId"] == chili || (string?)m["cookRecipeId"] == chili) > 0;
        Assert.False(await MadeAsync(new { part = "Sauce", recipeId = chili }));
        Assert.True(await MadeAsync(new { part = "Sauce", recipeId = chili, buy = false }));
        Assert.True(await MadeAsync(new { part = "Side", recipeId = chili }));

        var other = (string)(await ReadAsync(client, "save_meal", new { name = "Chilli night " + tag, dishes = new object[] { new { recipeId = chili } } }))["id"]!;
        var joined = await ReadAsync(client, "join_saved_meals", new { savedMealIds = new[] { id, other }, name = "Taco night " + tag });
        Assert.Equal("Taco night " + tag, (string)joined["name"]!);
        // The one that went is still found by its name.
        Assert.Equal((string)joined["id"]!, (string)Assert.Single((await ReadAsync(client, "list_saved_meals", new { query = "chilli night " + tag }))["savedMeals"]!.AsArray())!["id"]!);
        await CallAsync(client, "delete_saved_meal", new { savedMealId = burgers });
    }

    /// <summary>The question is about what the call would really do, however the assistant writes the id or the names.</summary>
    [Fact]
    public async Task What_the_person_is_asked_is_what_happens()
    {
        await using var client = await ConnectAsync("parent");
        using var person = await fixture.ApiClientAsync("parent");
        // The part's own words, which are first.
        async Task<string> AskedAsync(string tool, Dictionary<string, object?> with) => (await AllAsync(tool, with)).Split('\n')[0];
        async Task<string> AllAsync(string tool, Dictionary<string, object?> with)
        {
            var text = string.Concat((await client.CallToolAsync(tool, with, cancellationToken: Ct)).Content.OfType<TextContentBlock>().Select(c => c.Text));
            if (!text.StartsWith("Held:", StringComparison.Ordinal)) return text;
            var ask = JsonNode.Parse(await person.GetStringAsync("/v1/assistant-asks", Ct))!["asks"]!.AsArray().Last()!;
            (await person.PostAsync($"/v1/assistant-asks/{ask["id"]}:answer", new StringContent(tool == "update_person" && with.Count == 4 ? "{\"yes\":true}" : "{}", Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();
            return (string)ask["says"]!;
        }

        var name = "Vic" + Tag();
        var id = (string)(await ReadAsync(client, "add_person", new { name }))["id"]!;
        Assert.Equal($"Remove “{name}” from the household, the meals they're marked as eating or cooking, and the days they're out.", await AskedAsync("remove_person", new() { ["personId"] = id.ToUpperInvariant() }));
        // All of it, under the words for the part of it that has some.
        Assert.Equal($"Change “{name}”'s allergies from none to “nuts”.\nPerson: “{id}” (an id)\nAllergies: “nuts”\nName: “Someone else {name}”\nIs child: yes",
            await AllAsync("update_person", new() { ["personId"] = id, ["allergies"] = new[] { "nuts" }, ["name"] = "Someone else " + name, ["isChild"] = true }));
        Assert.StartsWith("Not found", await AskedAsync("remove_person", new() { ["personId"] = Guid.NewGuid().ToString() }));
        Assert.Equal($"Change “{name}”'s allergies from none to “nuts”.", await AskedAsync("update_person", new() { ["personId"] = id, ["allergies"] = new[] { "nuts" } }));
        var title = "Cake" + Tag();
        var recipe = (string)(await ReadAsync(client, "create_recipe", new { title, servings = 2, ingredients = new[] { "1 egg", "100 g sugar" }, steps = new[] { new { text = "Bake" } } }))["id"]!;
        Assert.Equal($"Replace the ingredients (2 now, 1 after) in the recipe “{title}”. What's there now can't be got back.", await AskedAsync("update_recipe", new() { ["recipeId"] = recipe, ["ingredients"] = new[] { "1 egg" } }));
        // A time that goes with the steps is one more thing lost. The noes so far are tidied by hand, as no more than three an hour are asked.
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        await using var tidy = data.CreateCommand("DELETE FROM home.assistant_asks");
        await tidy.ExecuteNonQueryAsync(Ct);
        await ReadAsync(client, "create_recipe", new { title = "Timed" + title, servings = 2, ingredients = new[] { "1 egg" }, steps = new object[] { new { text = "Bake", minutes = 20 }, new { text = "Rest", minutes = 5 } } });
        var timed = (string)(await ReadAsync(client, "search_recipes", new { query = "Timed" + title }))["recipes"]!.AsArray().Single()!["id"]!;
        Assert.Equal($"Replace the steps (2 now, 2 after) in the recipe “Timed{title}”. What's there now can't be got back. 1 step with a time now has none after.",
            await AskedAsync("update_recipe", new() { ["recipeId"] = timed, ["steps"] = new object[] { new { text = "Bake" }, new { text = "Rest", minutes = 6 } } }));
        Assert.DoesNotContain("Held", await AskedAsync("update_recipe", new() { ["recipeId"] = recipe, ["servings"] = 4 }));
        // So later tests have theirs.
        await tidy.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Search_across_the_parts_reaches_mise_for_an_assistant()
    {
        var title = "Zebra" + Tag();
        await using var client = await ConnectAsync("parent");
        await ReadAsync(client, "create_recipe", new { title, servings = 2, ingredients = new[] { "1 egg" }, steps = new[] { new { text = "Bake" } } });
        using var assistant = await fixture.AssistantAsync("parent");
        var proof = fixture.Factory.Services.GetRequiredService<Foyer.Host.Assistants.AssistantProof>();
        assistant.DefaultRequestHeaders.Add(Foyer.AssistantCall.Header, proof.Make(assistant.DefaultRequestHeaders.Authorization!.Parameter!, "mise", ["_parts/search"]));
        var found = await assistant.PostAsync("/mise/_parts/search", new StringContent($"{{\"q\":\"{title}\"}}", Encoding.UTF8, "application/json"), Ct);
        Assert.Contains(title, await found.Content.ReadAsStringAsync(Ct));
    }
}
