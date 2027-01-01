using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mise.IntegrationTests;

[Collection(MiseCollection.Second)]
public class LeftoversApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int weekOffset;

    // Each test plans in its own far-future week, clear of the other plan tests' weeks.
    private static DateOnly FreshSaturday() => new DateOnly(2036, 1, 5).AddDays(7 * Interlocked.Increment(ref weekOffset));

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private static string Text(JsonNode node, string name) => node[name]?.GetValue<string>() ?? "";

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<List<string>> FieldViolationsAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!["details"]!.AsArray()
            .SelectMany(d => d!["fieldViolations"]?.AsArray() ?? [])
            .Select(v => v!["field"]!.GetValue<string>())
            .ToList();
    }

    private static async Task<string> RecipeAsync(HttpClient parent, string title, int servings, params object[] ingredients) =>
        Text(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new { title, servings, ingredients }, Ct)), "id");

    private static Task<HttpResponseMessage> PlanAsync(HttpClient parent, object entry) => parent.PostAsJsonAsync("/mise/v1/meal-entries", entry, Ct);

    private static Task<HttpResponseMessage> LeftoversAsync(HttpClient parent, DateOnly date, string of, int servings = 0, string status = "MEAL_ENTRY_STATUS_PLANNED") =>
        PlanAsync(parent, new { date = D(date), slot = "MEAL_SLOT_DINNER", leftoversOfEntryId = of, servings, status });

    private static async Task<double?> GramsAsync(HttpClient client, DateOnly week, string key)
    {
        var list = await ReadAsync(await client.GetAsync($"/mise/v1/weeks/{D(week)}/shopping-list", Ct));
        var item = list["items"]!.AsArray().FirstOrDefault(i => Text(i!, "key") == key);
        if (item is null) return null;
        var amount = Assert.Single(item["amounts"]!.AsArray())!;
        var quantity = amount["quantity"]!.GetValue<double>();
        return Text(amount, "unit") == "kg" ? quantity * 1000 : quantity;
    }

    [Fact]
    public async Task Leftovers_add_servings_to_the_source_on_the_shopping_list()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, monday) = (saturday.AddDays(1), saturday.AddDays(2));
        var tag = Tag();
        var recipe = await RecipeAsync(parent, $"Roast {tag}", 6, new { name = $"beef{tag}", quantity = 600.0, unit = "g" });
        var roast = await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 6 }));
        Assert.Equal(600, await GramsAsync(parent, saturday, $"beef{tag}"));

        var leftovers = await ReadAsync(await LeftoversAsync(parent, monday, Text(roast, "id"), servings: 4));

        Assert.Equal("MEAL_KIND_LEFTOVERS", Text(leftovers, "kind"));
        Assert.Equal($"Leftovers: Roast {tag}", Text(leftovers, "recipeTitle"));
        Assert.Equal(D(sunday), Text(leftovers, "leftoversSourceDate"));
        Assert.Equal(Text(roast, "id"), Text(leftovers, "leftoversOfEntryId"));
        Assert.Equal(1000, await GramsAsync(parent, saturday, $"beef{tag}"));

        var week = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(saturday)}", Ct));
        var source = week["entries"]!.AsArray().Single(e => Text(e!, "id") == Text(roast, "id"))!;
        var use = Assert.Single(source["leftovers"]!.AsArray())!;
        Assert.Equal(D(monday), Text(use, "date"));
        Assert.Equal(4, use["servings"]!.GetValue<int>());
        Assert.Equal(Text(leftovers, "id"), Text(use, "entryId"));
        var read = week["entries"]!.AsArray().Single(e => Text(e!, "id") == Text(leftovers, "id"))!;
        Assert.Equal(D(sunday), Text(read, "leftoversSourceDate"));

        // The leftovers aren't bought for themselves: one recipe on the list.
        var list = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(saturday)}/shopping-list", Ct));
        var beef = list["items"]!.AsArray().Single(i => Text(i!, "key") == $"beef{tag}")!;
        Assert.Equal([$"Roast {tag}"], beef["recipeTitles"]!.AsArray().Select(t => t!.GetValue<string>()));
    }

    [Fact]
    public async Task Leftovers_count_across_the_week_boundary()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var friday = saturday.AddDays(6);
        var tag = Tag();
        var recipe = await RecipeAsync(parent, $"Curry {tag}", 4, new { name = $"lamb{tag}", quantity = 400.0, unit = "g" });
        // Typed servings: who's eating is shared by every test in the household.
        var curry = await ReadAsync(await PlanAsync(parent, new { date = D(friday), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 }));

        var leftovers = await ReadAsync(await LeftoversAsync(parent, friday.AddDays(2), Text(curry, "id"), servings: 4));

        Assert.Equal(4, leftovers["servings"]!.GetValue<int>());
        Assert.Equal(800, await GramsAsync(parent, saturday, $"lamb{tag}"));
        Assert.Null(await GramsAsync(parent, saturday.AddDays(7), $"lamb{tag}"));
    }

    [Fact]
    public async Task Leftovers_outside_the_fridge_window_are_refused()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var sunday = FreshSaturday().AddDays(1);
        var recipe = await RecipeAsync(parent, $"Lasagne {Tag()}", 6);
        var source = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe })), "id");

        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday, source)));
        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(7), source)));
        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(-1), source)));
        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(1), Guid.NewGuid().ToString())));
        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(1), "not-an-id")));
        var fresh = await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(3), source));
        Assert.False(fresh["leftoversPastFridge"]?.GetValue<bool>() ?? false);
    }

    [Fact]
    public async Task Leftovers_four_to_six_days_on_are_allowed_but_flagged_for_the_freezer()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var sunday = FreshSaturday().AddDays(1);
        var recipe = await RecipeAsync(parent, $"Chilli {Tag()}", 6);
        var source = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe })), "id");

        var late = await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(6), source));

        Assert.True(late["leftoversPastFridge"]?.GetValue<bool>());
        var week = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(sunday.AddDays(6))}", Ct));
        Assert.True(week["entries"]!.AsArray().Single(e => Text(e!, "id") == Text(late, "id"))!["leftoversPastFridge"]?.GetValue<bool>());
    }

    [Fact]
    public async Task Leftovers_need_a_planned_recipe()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var sunday = FreshSaturday().AddDays(1);
        var tag = Tag();
        var place = Text(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/takeaway-places", new { name = $"Thai Orchid {tag}" }, Ct)), "id");
        var takeaway = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", takeawayPlaceId = place })), "id");
        var recipe = await RecipeAsync(parent, $"Ramen {tag}", 4);
        var candidate = Text(await ReadAsync(await PlanAsync(parent,
            new { date = D(sunday), slot = "MEAL_SLOT_LUNCH", recipeId = recipe, status = "MEAL_ENTRY_STATUS_CANDIDATE" })), "id");

        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(1), takeaway)));
        Assert.Contains("leftovers_of_entry_id", await FieldViolationsAsync(await LeftoversAsync(parent, sunday.AddDays(1), candidate)));
    }

    [Fact]
    public async Task A_meal_with_leftovers_cannot_be_removed()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var sunday = FreshSaturday().AddDays(1);
        var recipe = await RecipeAsync(parent, $"Chicken {Tag()}", 4);
        var source = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe })), "id");
        var leftovers = Text(await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(1), source)), "id");

        var refused = await parent.DeleteAsync($"/mise/v1/meal-entries/{source}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode); // FAILED_PRECONDITION
        Assert.Contains("Monday's dinner is its leftovers.", await refused.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/meal-entries/{leftovers}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/meal-entries/{source}", Ct)).StatusCode);
    }

    /// <summary>The day's week, without what other classes' tests plan in it.</summary>
    private static async Task<List<JsonNode>> MealsAsync(HttpClient who, DateOnly day, string tag) =>
        [.. (await ReadAsync(await who.GetAsync($"/mise/v1/weeks/{D(day)}", Ct)))["entries"]!.AsArray().Select(e => e!).Where(e => Text(e, "recipeTitle").Contains(tag))];

    private static async Task<string> MadeAsync(HttpClient who, object entry) => Text(await ReadAsync(await PlanAsync(who, entry)), "id");

    private static async Task<int> PortionsAsync(HttpClient who, string batch) =>
        (await ReadAsync(await who.GetAsync("/mise/v1/freezer-batches?includeEmpty=true", Ct)))["batches"]!.AsArray().Single(b => Text(b!, "id") == batch)!["portions"]?.GetValue<int>() ?? 0;

    private static async Task<string> BatchAsync(HttpClient who, string name, int portions) =>
        Text(await ReadAsync(await who.PostAsJsonAsync("/mise/v1/freezer-batches", new { name, portions }, Ct)), "id");

    [Fact]
    public async Task A_meal_goes_with_its_leftovers_and_all_thats_served_with_them()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, tag) = (saturday.AddDays(1), Tag());
        var recipe = await RecipeAsync(parent, $"Roast {tag}", 4);
        var (soup, buns) = (await BatchAsync(parent, $"Soup {tag}", 6), await BatchAsync(parent, $"Buns {tag}", 8));
        var source = await MadeAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4, extraToFreeze = 2 });
        await MadeAsync(parent, new { withEntryId = source, freezerBatchId = buns, servings = 3 });
        var rice = await MadeAsync(parent, new { withEntryId = source, recipeId = await RecipeAsync(parent, $"Rice {tag}", 4) });
        var monday = Text(await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(1), source, servings: 2)), "id");
        // Served with Monday's: something from the freezer, and a salad that has leftovers of its own.
        await MadeAsync(parent, new { withEntryId = monday, freezerBatchId = soup, servings = 4 });
        var salad = await MadeAsync(parent, new { withEntryId = monday, recipeId = await RecipeAsync(parent, $"Salad {tag}", 4) });
        await ReadAsync(await PlanAsync(parent, new { date = D(sunday.AddDays(2)), slot = "MEAL_SLOT_LUNCH", leftoversOfEntryId = salad, servings = 1 }));
        // The rice's, and a suggestion nobody picked yet.
        await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(3), rice, servings: 1));
        await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(4), source, servings: 1, status: "MEAL_ENTRY_STATUS_CANDIDATE"));
        var other = await MadeAsync(parent, new { date = D(sunday.AddDays(4)), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 });
        Assert.Equal((2, 5), (await PortionsAsync(parent, soup), await PortionsAsync(parent, buns)));

        var refused = await parent.DeleteAsync($"/mise/v1/meal-entries/{source}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Monday's dinner, Wednesday's dinner and Thursday's dinner are its leftovers.", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(10, (await MealsAsync(parent, saturday, tag)).Count);

        var listed = (await ReadAsync(await parent.GetAsync($"/mise/v1/meal-entries?id={source}&withLeftovers=true", Ct)))["entries"]!.AsArray();
        Assert.Equal(9, listed.Count);
        Assert.Equal((source, 0), (Text(listed[0]!, "id"), listed.Count(e => Text(e!, "id") == other)));
        Assert.Equal(3, (await ReadAsync(await parent.GetAsync($"/mise/v1/meal-entries?id={source}", Ct)))["entries"]!.AsArray().Count);

        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/meal-entries/{source}?withLeftovers=true", Ct)).StatusCode);

        Assert.Equal([other], (await MealsAsync(parent, saturday, tag)).Select(e => Text(e, "id")));
        // What wasn't had is back in the freezer, for the meal and for its leftovers.
        Assert.Equal((6, 8), (await PortionsAsync(parent, soup), await PortionsAsync(parent, buns)));
    }

    [Fact]
    public async Task Leftovers_that_were_eaten_stay_when_their_meal_goes()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, tag) = (saturday.AddDays(1), Tag());
        var recipe = await RecipeAsync(parent, $"Ragu {tag}", 4);
        var source = await MadeAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 });
        var eaten = Text(await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(1), source, servings: 2)), "id");
        var ahead = Text(await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(2), source, servings: 2)), "id");
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{eaten}:cook", new { }, Ct));

        // Only what's still to come is in the way.
        var refused = await (await parent.DeleteAsync($"/mise/v1/meal-entries/{source}", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("Tuesday's dinner is its leftovers.", refused);
        Assert.DoesNotContain("Monday", refused);
        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/meal-entries/{source}?withLeftovers=true", Ct)).StatusCode);

        var left = Assert.Single(await MealsAsync(parent, saturday, tag));
        Assert.Equal((eaten, $"Leftovers: Ragu {tag}", "MEAL_KIND_LEFTOVERS", true), (Text(left, "id"), Text(left, "recipeTitle"), Text(left, "kind"), left["cooked"]!.GetValue<bool>()));
        Assert.Equal(("", ""), (Text(left, "leftoversOfEntryId"), Text(left, "leftoversSourceDate")));
        Assert.NotEqual(ahead, Text(left, "id"));
    }

    [Fact]
    public async Task A_dish_goes_with_its_leftovers_and_the_meal_stays()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, tag) = (saturday.AddDays(1), Tag());
        var meal = await MadeAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = await RecipeAsync(parent, $"Fish {tag}", 4) });
        var rice = await MadeAsync(parent, new { withEntryId = meal, recipeId = await RecipeAsync(parent, $"Rice {tag}", 4) });
        var later = await MadeAsync(parent, new { date = D(sunday.AddDays(1)), slot = "MEAL_SLOT_DINNER", recipeId = await RecipeAsync(parent, $"Curry {tag}", 4) });
        await MadeAsync(parent, new { withEntryId = later, leftoversOfEntryId = rice });

        // It's only part of Monday's.
        Assert.Contains("Part of Monday's dinner is its leftovers.", await (await parent.DeleteAsync($"/mise/v1/meal-entries/{rice}", Ct)).Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await parent.DeleteAsync($"/mise/v1/meal-entries/{rice}?withLeftovers=true", Ct)).StatusCode);

        Assert.Equal([meal, later], (await MealsAsync(parent, saturday, tag)).Select(e => Text(e, "id")));
    }

    [Fact]
    public async Task A_meal_that_didnt_happen_leaves_no_leftovers()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var (sunday, tag) = (saturday.AddDays(1), Tag());
        var soup = await BatchAsync(parent, $"Soup {tag}", 6);
        var source = await MadeAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = await RecipeAsync(parent, $"Roast {tag}", 4) });
        var monday = Text(await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(1), source, servings: 2)), "id");
        await MadeAsync(parent, new { withEntryId = monday, freezerBatchId = soup, servings = 4 });

        var refused = await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{source}:skip", new { reason = "Ate out" }, Ct);
        Assert.Contains("Monday's dinner is its leftovers.", await refused.Content.ReadAsStringAsync(Ct));
        await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{source}:skip", new { reason = "Ate out", withLeftovers = true }, Ct));

        var left = Assert.Single(await MealsAsync(parent, saturday, tag));
        Assert.Equal((source, "MEAL_ENTRY_STATUS_SKIPPED", "Ate out"), (Text(left, "id"), Text(left, "status"), Text(left, "reason")));
        Assert.Equal(6, await PortionsAsync(parent, soup));
    }

    [Fact]
    public async Task Candidate_leftovers_add_nothing_until_chosen()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var saturday = FreshSaturday();
        var sunday = saturday.AddDays(1);
        var tag = Tag();
        var recipe = await RecipeAsync(parent, $"Pork {tag}", 4, new { name = $"pork{tag}", quantity = 1.0, unit = "kg" });
        var source = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 })), "id");

        var candidate = await ReadAsync(await LeftoversAsync(parent, sunday.AddDays(2), source, servings: 2, status: "MEAL_ENTRY_STATUS_CANDIDATE"));
        Assert.Equal(1000, await GramsAsync(parent, saturday, $"pork{tag}"));
        var week = await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{D(saturday)}", Ct));
        Assert.Empty(week["entries"]!.AsArray().Single(e => Text(e!, "id") == source)!["leftovers"]?.AsArray() ?? []);

        var chosen = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/meal-entries/{Text(candidate, "id")}:choose", new { }, Ct));
        Assert.Equal("MEAL_ENTRY_STATUS_PLANNED", Text(chosen, "status"));
        Assert.Equal(1500, await GramsAsync(parent, saturday, $"pork{tag}"));
    }

    [Fact]
    public async Task A_child_cannot_plan_leftovers()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var sunday = FreshSaturday().AddDays(1);
        var recipe = await RecipeAsync(parent, $"Stew {Tag()}", 4);
        var source = Text(await ReadAsync(await PlanAsync(parent, new { date = D(sunday), slot = "MEAL_SLOT_DINNER", recipeId = recipe })), "id");

        Assert.Equal(HttpStatusCode.Forbidden, (await LeftoversAsync(child, sunday.AddDays(1), source)).StatusCode);
    }
}
