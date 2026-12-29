using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>Looking through foods and meals: what each says of itself, what's left when some are asked for, and the way from there to logging one.</summary>
public class FoodsPagesTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Larder(Food Milk, Food Yoghurt, Food Egg, Food Pear, Food Leek, Meal Bircher, int Dairy);

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api, Larder Has)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        var api = await app.ApiAsync();
        int dairy;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var kind = db.FoodClassifications.Add(new() { Name = "Dairy" }).Entity;
            await db.SaveChangesAsync(Ct);
            dairy = kind.Id;
        }

        var milk = await api.PostAsync<Food>("foods", new Food { Name = "Milk", Tier = FoodTier.Ingredient, Allergen = true, KindIds = { dairy } });
        var (yoghurt, egg, pear, leek) = (await api.FoodAsync("Greek yoghurt", from: milk.Id), await api.FoodAsync("Egg", allergen: true), await api.PostAsync<Food>("foods", new Food { Name = "Pear", Tier = FoodTier.Ingredient, EveryDays = 10 }), await api.FoodAsync("Leek"));
        var bircher = await api.PostAsync<Meal>("meals", new Meal { Name = "Bircher", Foods = { new MealFood { FoodId = yoghurt.Id, Amount = "2 spoons" }, new MealFood { FoodId = pear.Id } } });
        // Pear three times, once in the meal; egg long ago.
        await ServeAsync(api, 24 * 30, egg.Id);
        await ServeAsync(api, 96, pear.Id);
        await ServeAsync(api, 72, pear.Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(48), TimeZone = Sydney, MealIds = { bircher.Id }, MealOfDay = MealOfDay.Lunch, Notes = "Loved it" });
        return (app, await app.SignInAsync("sam"), api, new(milk, yoghurt, egg, pear, leek, bircher, dairy));
    }

    private static Task<CreateServingsResponse> ServeAsync(HttpClient api, double hoursAgo, params int[] foods) =>
        api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hoursAgo), TimeZone = Sydney, FoodIds = { foods } });
    private static Task ReactAsync(HttpClient api, params int[] foods) =>
        api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Moderate, FoodIds = { foods } });

    /// <summary>The names on the page, in order, and what each tile says.</summary>
    private static List<string> Names(string page) => [.. Regex.Matches(page, "class=\"fname\"[^>]*>([^<]+)<").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))];
    private static string Tile(string page, string name) => Browsing.Words(page.Split("<div class=\"fc\"").Single(t => t.Contains($">{name}</a>", StringComparison.Ordinal)).Split("</details>")[0]);

    /// <summary>Deleting egg takes it out of the list, and not out of the omelette.</summary>
    [Fact]
    public async Task An_allergen_thats_been_deleted_is_still_in_what_was_made_from_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var omelette = await api.FoodAsync("Omelette", from: has.Egg.Id);
        var wrap = await api.FoodAsync("Omelette wrap", from: omelette.Id);
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = wrap.Id }, new MealFood { FoodId = has.Pear.Id } } });
        var fried = await api.PostAsync<Meal>("meals", new Meal { Name = "Fried", Foods = { new MealFood { FoodId = has.Egg.Id } } });
        // The allergen itself, and then one in the middle.
        foreach (var gone in (int[])[has.Egg.Id, omelette.Id])
        {
            await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{gone}");
            foreach (var page in new[] { await browser.PageAsync("/feeding/foods"), await browser.PageAsync("/feeding/foods?show=allergens") })
                foreach (var name in (string[])["Omelette wrap", "Brunch", "Fried"]) Assert.Contains("Has Egg", Tile(page, name));
            var words = Browsing.Words(await browser.PageAsync($"/feeding/meals/{brunch.Id}"));
            Assert.Contains("Allergens: 1 of 2 foods. Egg.", words);
            Assert.Contains("Allergens: 1 of 1 food. Egg.", Browsing.Words(await browser.PageAsync($"/feeding/meals/{fried.Id}")));
            Assert.Matches("(?s)data-is=\"[^\"]*allergens[^\"]*\"(?:(?!</label>).)*Omelette wrap", await browser.PageAsync("/feeding/log/solids"));
        }
    }

    /// <summary>It was saved and the answer never came, so it's pressed again when there's a signal.</summary>
    [Fact]
    public async Task Logged_in_a_press_whose_answer_was_lost_its_still_logged_once()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var (page, what) = (await browser.PageAsync($"/feeding/foods/{has.Pear.Id}"), $"food-{has.Pear.Id}");
        using (await browser.SubmitAsync(page, "log-now", ("what", what))) { }
        var had = Assert.Single(await HadAsync(api));
        await using (var db = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await db.OpenAsync(Ct);
            await using var older = new Npgsql.NpgsqlCommand($"""UPDATE "SolidFoodLogs" SET "LoggedAt" = "LoggedAt" - interval '5 minutes' WHERE "Id" = {had.Id[5..]}""", db);
            Assert.Equal(1, await older.ExecuteNonQueryAsync(Ct));
        }

        using var again = await browser.SubmitAsync(page, "log-now", ("what", what));
        Assert.EndsWith($"done=already-{had.Id}", again.Headers.Location!.OriginalString);
        Assert.Single(await HadAsync(api));
        // The page that came is a new one, for another helping.
        using (await browser.SubmitAsync(await browser.PageAsync(again.Headers.Location.OriginalString), "log-now", ("what", what))) { }
        Assert.Equal(2, (await HadAsync(api)).Count);
    }

    /// <summary>A reaction to pear crumble may have been to the pear. The grid by day doesn't offer it, and nor does any other page.</summary>
    [Fact]
    public async Task Whats_in_a_reacted_food_isnt_offered_and_says_why()
    {
        const string Says = "Could be what a reaction was to";
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var crumble = await api.FoodAsync("Crumble", from: has.Pear.Id);
        Assert.Contains($"/feeding/log/solids?food={has.Pear.Id}\"", await browser.PageAsync("/feeding/foods"));
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { has.Pear.Id }, TimeZone = Sydney, Time = Rest.Ago(24 * 2) });
        Assert.Contains("Pear", First(await browser.PageAsync("/feeding/log/solids")));
        var tomorrow = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, Sydney).AddDays(1);
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{tomorrow:yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner, Items = { new PlannedItem { FoodId = has.Pear.Id } } });
        // What's made with it may have the same in it, however far off.
        var puree = await api.PostAsync<Food>("foods", new Food { Name = "Fruit puree", Tier = FoodTier.Food, MadeFrom = { has.Pear.Id }, EveryDays = 2 });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { puree.Id }, TimeZone = Sydney, Time = Rest.Ago(24 * 5) });
        var tea = await api.PostAsync<Meal>("meals", new Meal { Name = "Afternoon tea", Foods = { new MealFood { FoodId = puree.Id } } });
        Assert.Contains("Overdue", Tile(await browser.PageAsync("/feeding/foods"), "Fruit puree"));
        await ReactAsync(api, crumble.Id);
        // Planned before then, it stays, and says so.
        Assert.Contains($"Pear {Says}", Browsing.Words(await browser.PageAsync("/feeding/solids/plan")));
        Assert.Contains("Pear (could be what a reaction was to)", Browsing.Words(await browser.PageAsync("/feeding/today")));
        var page = await browser.PageAsync("/feeding/foods");
        Assert.DoesNotContain($"/feeding/log/solids?food={has.Pear.Id}\"", page);
        Assert.Contains(Says, Tile(page, "Pear"));
        Assert.DoesNotContain(Says, Tile(page, "Leek"));
        foreach (var (name, key) in ((string, string)[])[("Fruit puree", $"food={puree.Id}"), ("Afternoon tea", $"meal={tea.Id}")])
        {
            Assert.DoesNotContain($"/feeding/log/solids?{key}\"", page);
            Assert.Contains(Says, Tile(page, name));
            Assert.DoesNotContain("Overdue", Tile(page, name));
        }

        using var found = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "e"));
        var hits = Browsing.Words(await found.Content.ReadAsStringAsync(Ct));
        foreach (var hit in (string[])["Pear Food, could be what a reaction was to", "Fruit puree Food, could be what a reaction was to", "Afternoon tea Meal, could be what a reaction was to", "Crumble Food, reaction recorded"]) Assert.Contains(hit, hits);
        var own = await browser.PageAsync($"/feeding/foods/{has.Pear.Id}");
        Assert.Contains(Says, Browsing.Words(own));
        Assert.DoesNotContain($"value=\"food-{has.Pear.Id}\"", own);
        var row = Regex.Match(await browser.PageAsync("/feeding/solids?all=true"), $"(?s)<tr data-food=\"{has.Pear.Id}\".*?</tr>").Value;
        Assert.Contains(Says, Browsing.Words(row));
        Assert.DoesNotContain("Named like", Browsing.Words(row));
        // Nor is it put first where a meal is logged.
        Assert.DoesNotMatch("Pear|Fruit puree", First(await browser.PageAsync("/feeding/log/solids")));
    }

    /// <summary>Bread may be an allergen where nobody has said the flour in it is. What Foods holds back isn't due anywhere else.</summary>
    [Fact]
    public async Task An_allergen_a_reaction_may_have_been_to_is_never_due()
    {
        const string Says = "Could be what a reaction was to";
        var (app, browser, api, _) = await OpenAsync();
        await using var __ = app;
        var flour = await api.FoodAsync("Flour");
        var bread = await api.PostAsync<Food>("foods", new Food { Name = "Bread", Tier = FoodTier.Food, Allergen = true, EveryDays = 2, MadeFrom = { flour.Id } });
        var crumble = await api.FoodAsync("Crumble", from: flour.Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { bread.Id }, TimeZone = Sydney, Time = Rest.Ago(24 * 9) });
        async Task<Allergen> ItAsync() => (await api.GetAsync<ListAllergensResponse>($"allergens?time_zone={Sydney}")).Allergens.Single(a => a.FoodId == bread.Id);
        Assert.Equal((FoodState.Overdue, false), await ItAsync() is var before ? (before.State, before.WithinReacted) : default);
        Assert.Contains("2 due", Browsing.Words(await browser.PageAsync("/feeding/more")));
        await ReactAsync(api, crumble.Id);
        Assert.Equal((FoodState.Fine, true, 0, ""), await ItAsync() is var it ? (it.State, it.WithinReacted, it.EveryDays, it.DueDate) : default);
        Assert.Contains("1 due", Browsing.Words(await browser.PageAsync("/feeding/more")));
        var today = await browser.PageAsync("/feeding/today");
        var tile = Browsing.Words(Regex.Match(today, $"(?s)<details class=\"al\" id=\"allergen-{bread.Id}\" name=\"allergen\" data-state=\"reacted\".*?</details>").Value);
        Assert.Contains(Says, tile);
        Assert.Contains("Ask your doctor before giving it", tile);
        Assert.Contains($"{Says} (1)", Browsing.Words(today));
        Assert.DoesNotContain("Overdue", tile);
        var row = Browsing.Words(Regex.Match(await browser.PageAsync("/feeding/solids"), $"(?s)<div class=\"li\"><span class=\"grow\"><a class=\"over-row\" href=\"/feeding/foods/{bread.Id}\".*?</div>").Value);
        Assert.Matches($"Bread {Says}.*Ask your doctor before giving it", row);
        Assert.DoesNotContain("Overdue", row);
    }

    /// <summary>A reaction to egg counts for the omelette, and says nothing of the milk in it. An allergen that's kept up is still asked for.</summary>
    [Fact]
    public async Task What_else_is_in_something_made_from_a_reacted_food_is_still_offered()
    {
        var (app, browser, api, _) = await OpenAsync();
        await using var __ = app;
        var egg = await api.FoodAsync("Hen egg", allergen: true);
        var milk = await api.PostAsync<Food>("foods", new Food { Name = "Goat milk", Tier = FoodTier.Food, Allergen = true, EveryDays = 3 });
        var oil = await api.FoodAsync("Olive oil");
        await api.FoodAsync("Omelette", from: [egg.Id, milk.Id, oil.Id]);
        var yoghurt = await api.FoodAsync("Yoghurt pot", from: milk.Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { milk.Id, oil.Id, yoghurt.Id }, TimeZone = "Australia/Sydney", Time = Rest.Ago(24 * 5) });
        await ReactAsync(api, egg.Id);
        var (page, week) = (await browser.PageAsync("/feeding/foods"), await browser.PageAsync("/feeding/solids?all=true"));
        foreach (var food in (Food[])[milk, oil, yoghurt])
        {
            Assert.Contains($"/feeding/log/solids?food={food.Id}\"", page);
            Assert.DoesNotMatch("reacted to|reaction was to", Tile(page, food.Name));
            Assert.Contains($"value=\"food-{food.Id}\"", await browser.PageAsync($"/feeding/foods/{food.Id}"));
            var row = Regex.Match(week, $"(?s)<tr data-food=\"{food.Id}\".*?</tr>").Value;
            Assert.Contains($"/feeding/log/solids?food={food.Id}&", row.Replace("&amp;", "&", StringComparison.Ordinal));
            Assert.DoesNotMatch("reacted to|reaction was to", Browsing.Words(row));
            Assert.Contains(food.Name, First(await browser.PageAsync("/feeding/log/solids")));
        }

        Assert.Contains("Overdue", Tile(page, "Goat milk"));
        Assert.Contains("Reaction recorded", Tile(page, "Omelette"));
    }

    /// <summary>What's put before all the rest where a meal is logged.</summary>
    private static string First(string html) => Browsing.Words(string.Concat(Regex.Matches(html, "(?s)<p class=\"sub\">(Planned for today|Lately)</p>.*?</div>").Select(m => m.Value)));

    /// <summary>Called after what was reacted to, and nobody said what it's made from.</summary>
    [Fact]
    public async Task Whats_only_named_after_a_reacted_food_isnt_offered()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var fingers = await api.PostAsync<Food>("foods", new Food { Name = "Egg fingers", Tier = FoodTier.Food, EveryDays = 3 });
        var (free, plate) = (await api.FoodAsync("Egg-free pancakes"), await api.PostAsync<Meal>("meals", new Meal { Name = "Egg plate", Foods = { new MealFood { FoodId = has.Pear.Id } } }));
        await ServeAsync(api, 24 * 10, fingers.Id);
        await ReactAsync(api, has.Egg.Id);
        // Also once the egg is deleted.
        for (var pass = 0; pass < 2; pass++)
        {
            var page = await browser.PageAsync("/feeding/foods");
            Assert.DoesNotContain($"/feeding/log/solids?food={fingers.Id}\"", page);
            Assert.DoesNotContain($"/feeding/log/solids?meal={plate.Id}\"", page);
            Assert.Contains($"/feeding/log/solids?food={free.Id}\"", page);
            Assert.Contains($"/feeding/log/solids?food={has.Pear.Id}\"", page);
            // Nor said to be due, which would be asking for it.
            Assert.DoesNotContain("Egg fingers", Names(await browser.PageAsync("/feeding/foods?show=due")));
            Assert.DoesNotContain($"/feeding/log/solids?food={fingers.Id}&", WebUtility.HtmlDecode(await browser.PageAsync("/feeding/solids")));
            Assert.DoesNotContain($"/feeding/log/solids?food={fingers.Id}\"", await browser.PageAsync($"/feeding/foods/{fingers.Id}"));
            if (pass == 0) await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{has.Egg.Id}");
        }
    }

    /// <summary>An allergen called after a reacted one, and what has it in it: not due, not still to try, not planned, not had lately, and no way into a meal.</summary>
    [Fact]
    public async Task An_allergen_only_named_after_a_reacted_one_is_never_asked_for()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var powder = await api.PostAsync<Food>("foods", new Food { Name = "Egg powder", Tier = FoodTier.Ingredient, Allergen = true });
        var custard = await api.FoodAsync("Egg custard");
        // Says nothing of egg itself, nor does the meal.
        var cake = await api.FoodAsync("Sponge", from: powder.Id);
        var plate = await api.PostAsync<Meal>("meals", new Meal { Name = "Big breakfast", Foods = { new MealFood { FoodId = powder.Id }, new MealFood { FoodId = has.Pear.Id } } });
        await ServeAsync(api, 24 * 10, powder.Id);
        await ServeAsync(api, 24 * 9, cake.Id);
        var today = LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal
        {
            Date = $"{today:yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner,
            Items = { new PlannedItem { FoodId = powder.Id }, new PlannedItem { FoodId = cake.Id }, new PlannedItem { MealId = plate.Id }, new PlannedItem { FoodId = has.Leek.Id } },
        });
        Assert.Contains("Overdue", Row(await browser.PageAsync("/feeding/solids"), powder.Id));
        await ReactAsync(api, has.Egg.Id);

        var allergen = (await api.GetFromJsonAsync<System.Text.Json.JsonElement>($"/feeding/v1/allergens?time_zone={Sydney}", Ct)).GetProperty("allergens").EnumerateArray().Single(a => a.GetProperty("name").GetString() == "Egg powder");
        Assert.DoesNotContain("DUE", allergen.GetProperty("state").GetString());
        Assert.Equal("", allergen.GetProperty("dueDate").GetString());
        Assert.True(allergen.GetProperty("namedReacted").GetBoolean());
        var row = Row(await browser.PageAsync("/feeding/solids"), powder.Id);
        Assert.DoesNotContain("due", row, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ask your doctor before giving it", row);
        var tile = Browsing.Words(Regex.Match(await browser.PageAsync("/feeding/today"), $"(?s)id=\"allergen-{powder.Id}\".*?</details>").Value);
        Assert.DoesNotContain("due", tile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ask your doctor before giving it", tile);

        var foods = await browser.PageAsync("/feeding/foods");
        foreach (var name in (string[])["Egg powder", "Egg custard", "Sponge", "Big breakfast"]) Assert.DoesNotContain("/feeding/log/solids", foods.Split("<div class=\"fc\"").Single(t => t.Contains($">{name}</a>", StringComparison.Ordinal)).Split("</details>")[0]);
        var never = Names(await browser.PageAsync("/feeding/foods?show=never"));
        Assert.DoesNotContain("Egg custard", never);
        Assert.DoesNotContain("Big breakfast", never);
        Assert.Contains("Greek yoghurt", Names(await browser.PageAsync("/feeding/foods")));
        foreach (var food in (Food[])[powder, custard, cake]) Assert.DoesNotContain("/feeding/meals/new?from=", await browser.PageAsync($"/feeding/foods/{food.Id}"));
        Assert.Contains("/feeding/meals/new?from=", await browser.PageAsync($"/feeding/foods/{has.Pear.Id}"));

        var form = await browser.PageAsync("/feeding/log/solids");
        var planned = Regex.Match(form, "(?s)Planned for today</p>(.*?)<p class=\"sub\"").Groups[1].Value;
        var lately = Regex.Match(form, "(?s)Lately</p>(.*?)<p class=\"sub\"").Groups[1].Value;
        Assert.Contains("Leek", planned);
        Assert.Contains("Pear", lately);
        foreach (var name in (string[])["Egg powder", "Sponge", "Big breakfast"]) Assert.DoesNotContain(name, planned + lately);
        // Still there to say it was eaten.
        Assert.Contains($"name=\"food_ids\" value=\"{powder.Id}\"", form);
    }

    /// <summary>Wherever one is shown it says why it isn't offered, and never that there was a reaction to it: there wasn't.</summary>
    [Fact]
    public async Task Whats_only_named_after_a_reacted_food_says_so_everywhere()
    {
        const string Says = "Named like something reacted to";
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var powder = await api.PostAsync<Food>("foods", new Food { Name = "Egg powder", Tier = FoodTier.Ingredient, Allergen = true });
        var plate = await api.PostAsync<Meal>("meals", new Meal { Name = "Big breakfast", Foods = { new MealFood { FoodId = powder.Id } } });
        await ServeAsync(api, 24, powder.Id);
        var today = LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{today:yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner, Items = { new PlannedItem { FoodId = powder.Id }, new PlannedItem { MealId = plate.Id } } });
        Assert.DoesNotContain(Says, Browsing.Words(await browser.PageAsync("/feeding/foods")));
        await ReactAsync(api, has.Egg.Id);

        var food = Browsing.Words(await browser.PageAsync($"/feeding/foods/{powder.Id}"));
        Assert.Contains(Says, food);
        Assert.Contains("Ask your doctor before giving it.", food);
        var meal = Browsing.Words(await browser.PageAsync($"/feeding/meals/{plate.Id}"));
        Assert.Contains(Says, meal);
        Assert.Contains("Ask your doctor before giving it.", meal);
        var cards = await browser.PageAsync("/feeding/foods");
        foreach (var name in (string[])["Egg powder", "Big breakfast"]) Assert.Contains(Says, Tile(cards, name));
        Assert.Contains(Says, Browsing.Words(await browser.PageAsync("/feeding/foods?view=list")));
        Assert.Contains(Says, Browsing.Words(await browser.PageAsync("/feeding/foods?view=from")));
        var picker = await browser.PageAsync("/feeding/log/solids");
        Assert.Contains(Says, Browsing.Words(Regex.Match(picker, $"(?s)name=\"food_ids\" value=\"{powder.Id}\".*?</label>").Value));
        // In the order of when each was last given, it's with what was reacted to and not at the top.
        Assert.Contains("data-last=\"\"", Regex.Match(picker, $"<label class=\"pick\"[^>]*><input[^>]*name=\"food_ids\" value=\"{powder.Id}\"").Value);
        var week = Browsing.Words(Regex.Match(await browser.PageAsync("/feeding/solids"), $"(?s)<tr data-food=\"{powder.Id}\".*?</tr>").Value);
        Assert.Contains(Says, week);
        Assert.DoesNotContain("Reaction recorded", week);
        // Planned before the reaction, it's marked and not taken off.
        Assert.Equal(2, Regex.Count(Browsing.Words(await browser.PageAsync("/feeding/solids/plan")), Says));
        Assert.Contains("Egg powder (named like something reacted to)", Browsing.Words(await browser.PageAsync("/feeding/today")));
    }

    private static string Row(string page, int allergen) => Browsing.Words(Regex.Match(page, $"(?s)<a class=\"over-row\" href=\"/feeding/foods/{allergen}\".*?</div>").Value);

    [Fact]
    public async Task Each_card_says_how_often_and_when_and_leads_to_logging_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var page = await browser.PageAsync("/feeding/foods");
        Assert.Matches("×3.*last .*every 10 days", Tile(page, "Pear"));
        Assert.Matches("Allergen.*Dairy.*×0.*in other foods", Tile(page, "Milk"));
        // The kind is the milk's.
        Assert.Matches("Has Milk Dairy.*×1", Tile(page, "Greek yoghurt"));
        Assert.Contains("Not given yet", Tile(page, "Leek"));
        Assert.Matches("Has Milk.*Greek yoghurt, Pear.*×1", Tile(page, "Bircher"));
        // By kind, and in each the most given first.
        Assert.Equal(["shelf-meals", "shelf-allergens", "shelf-other"], Regex.Matches(page, "id=\"(shelf-[a-z0-9-]+)\"").Select(m => m.Groups[1].Value));
        Assert.Equal(["Bircher", "Egg", "Greek yoghurt", "Milk", "Pear", "Leek"], Names(page));

        // One tap, and it's chosen.
        Assert.Contains($"href=\"/feeding/log/solids?food={has.Pear.Id}\"", page);
        Assert.Contains($"href=\"/feeding/log/solids?meal={has.Bircher.Id}\"", page);
        var form = await browser.PageAsync($"/feeding/log/solids?meal={has.Bircher.Id}");
        Assert.Matches($"name=\"meal_ids\" value=\"{has.Bircher.Id}\"[^>]* checked", form);
        Assert.Matches("Chosen.*Bircher.*Lately", Browsing.Words(form));
        using var saved = await browser.SubmitAsync(form, "log-solids");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(2, (await api.GetAsync<Meal>($"meals/{has.Bircher.Id}")).TimesGiven);
        using var piece = await browser.PieceAsync(HttpMethod.Get, $"/feeding/log/solids/panel?food={has.Leek.Id}", "/feeding/foods");
        Assert.Matches($"name=\"food_ids\" value=\"{has.Leek.Id}\"[^>]* checked", await piece.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Only_what_was_asked_for_is_shown_and_the_list_goes_by_any_column()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        async Task<List<string>> ShownAsync(string query) => Names(await browser.PageAsync("/feeding/foods?" + query));
        Assert.Equal(["Bircher", "Egg", "Greek yoghurt", "Milk"], await ShownAsync("show=allergens"));
        Assert.Equal(["Egg"], await ShownAsync("show=due"));
        Assert.Equal(["Leek"], await ShownAsync("show=never"));
        Assert.Equal(["Bircher"], await ShownAsync("type=meal"));
        Assert.Equal(["Egg", "Milk", "Pear", "Leek"], await ShownAsync("type=ingredient"));
        Assert.Equal(["Bircher", "Greek yoghurt", "Milk"], await ShownAsync($"kind={has.Dairy}"));
        Assert.Equal(["Egg", "Milk", "Pear"], await ShownAsync("every=10"));
        Assert.Equal(["Egg", "Milk"], await ShownAsync("every=7"));
        Assert.Equal(["Bircher", "Egg", "Greek yoghurt", "Leek", "Milk", "Pear"], await ShownAsync("view=list"));
        Assert.Equal("Pear", (await ShownAsync("view=list&sort=-times"))[0]);
        Assert.Equal("Egg", (await ShownAsync("view=list&sort=state"))[0]);
        Assert.Contains("aria-sort=\"descending\"", await browser.PageAsync("/feeding/foods?view=list&sort=-times"));
        // Nonsense is as if it weren't said, and what's chosen goes along from view to view.
        Assert.Equal(6, (await ShownAsync("view=globe&show=%3Cb%3E&kind=x&every=-4&sort=colour")).Count);
        Assert.Contains("href=\"/feeding/foods?view=list&amp;show=due\"", await browser.PageAsync("/feeding/foods?show=due"));
        Assert.Contains("Nothing fits that", Browsing.Words(await browser.PageAsync("/feeding/foods?type=meal&show=never")));

        // After a reaction it's under that, and nowhere it could be taken for an idea.
        await ReactAsync(api, has.Yoghurt.Id, has.Egg.Id);
        Assert.Equal(["Bircher", "Egg", "Greek yoghurt", "Milk"], await ShownAsync("show=reacted"));
        Assert.Empty(await ShownAsync("show=due"));
        Assert.Equal(["Leek"], await ShownAsync("show=never"));
        foreach (var view in (string[])["cards", "list", "from"])
        {
            var page = await browser.PageAsync("/feeding/foods?view=" + view);
            Assert.DoesNotContain($"/feeding/log/solids?food={has.Milk.Id}\"", page);
            Assert.DoesNotContain($"/feeding/log/solids?meal={has.Bircher.Id}\"", page);
        }
    }

    [Fact]
    public async Task Whats_made_from_what_runs_from_the_milk_to_the_meal()
    {
        var (app, browser, _, has) = await OpenAsync();
        await using var _a = app;
        var page = await browser.PageAsync("/feeding/foods?view=from");
        // The meal is under both of what's in it, and what's in nothing is on its own.
        Assert.Equal(["Milk", "Greek yoghurt", "Bircher", "Pear", "Bircher", "Egg", "Leek"], Names(page));
        Assert.Matches("(?s)>Milk<.*<ul>.*>Greek yoghurt<.*<ul>.*>Bircher<", page);
        Assert.True(page.IndexOf(">Egg</a>", StringComparison.Ordinal) > page.IndexOf("On their own", StringComparison.Ordinal));
        // A branch stays for the sake of what's on it.
        Assert.Equal(["Milk", "Greek yoghurt", "Bircher", "Pear", "Bircher"], Names(await browser.PageAsync("/feeding/foods?view=from&type=meal")));

        // Two that today's app has each made from the other don't go round for ever, or go missing.
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            db.Add(new Feeding.Models.Solids.SolidFoodHierarchy { ParentId = has.Yoghurt.Id, ChildId = has.Milk.Id });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Contains("Milk", Names(await browser.PageAsync("/feeding/foods?view=from")));
        await browser.PageAsync("/feeding/foods");
    }

    [Fact]
    public async Task A_food_and_a_meal_each_show_when_they_were_had()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var meal = Browsing.Words(await browser.PageAsync($"/feeding/meals/{has.Bircher.Id}"));
        Assert.Matches("Given once.*Allergens: 1 of 2 foods. Milk.*Greek yoghurt.*2 spoons.*In the last 3 months.*Lunch, Loved it", meal);
        var pear = await browser.PageAsync($"/feeding/foods/{has.Pear.Id}");
        Assert.Matches("Given 3 times.*Meant to be given every 10 days.*In the last 3 months.*in Bircher", Browsing.Words(pear));
        Assert.Contains($"href=\"/feeding/log/solids?food={has.Pear.Id}\"", pear);
        Assert.Contains("href=\"/feeding/timeline/meal/", pear);
        // Milk was only ever in something.
        Assert.Matches("Not given by itself yet. Had in other foods.*in Bircher", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Milk.Id}")));

        // From a food to recording what it did, with it chosen; and then nothing here offers it.
        Assert.Matches($"name=\"food_ids\" value=\"{has.Milk.Id}\"[^>]* checked", await browser.PageAsync($"/feeding/log/reaction?food={has.Milk.Id}"));
        await ReactAsync(api, has.Milk.Id);
        foreach (var path in (string[])[$"foods/{has.Yoghurt.Id}", $"meals/{has.Bircher.Id}"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            Assert.Contains("Ask your doctor before giving it again", Browsing.Words(page));
            Assert.DoesNotContain("href=\"/feeding/log/solids", page[page.IndexOf("id=\"main\"", StringComparison.Ordinal)..]);
        }
    }

    [Fact]
    public async Task A_food_is_made_into_a_meal_of_what_its_made_from()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        Assert.Contains($"href=\"/feeding/meals/new?from={has.Yoghurt.Id}\"", await browser.PageAsync($"/feeding/foods/{has.Yoghurt.Id}"));
        var form = await browser.PageAsync($"/feeding/meals/new?from={has.Yoghurt.Id}");
        Assert.Contains("Greek yoghurt stays as a food too", Browsing.Words(form));
        using var saved = await browser.SubmitAsync(form, "recipe", ($"amount_{has.Milk.Id}", "Half a cup"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var made = (await api.GetAsync<ListMealsResponse>("meals")).Meals.Single(m => m.Name == "Greek yoghurt");
        Assert.Equal([(has.Milk.Id, "Half a cup")], made.Foods.Select(f => (f.FoodId, f.Amount)));
        await browser.PageAsync("/feeding/meals/new?from=99999");
    }

    [Fact]
    public async Task The_picker_marks_allergens_and_knows_which_are_which()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        await ReactAsync(api, has.Egg.Id);
        var page = await browser.PageAsync("/feeding/log/solids");
        string Box(int food) => Regex.Match(page, $"<label class=\"pick\"[^>]*>\\s*<input[^>]*name=\"food_ids\" value=\"{food}\".*?</label>", RegexOptions.Singleline).Value;
        Assert.Contains("aria-description=\"Allergen\"", Box(has.Milk.Id));
        Assert.Contains("aria-description=\"Has Milk\"", Box(has.Yoghurt.Id));
        Assert.DoesNotContain("aria-description", Box(has.Pear.Id));
        // What was reacted to is an allergen still, and neither due nor something to try.
        Assert.Contains("data-is=\"allergens\"", Box(has.Egg.Id));
        Assert.Contains("data-is=\"never\"", Box(has.Leek.Id));
        Assert.Contains("lately", Box(has.Pear.Id));
        Assert.DoesNotContain("data-only=\"due\"", page);
    }

    [Fact]
    public async Task What_was_had_only_in_something_else_since_says_so()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        // Egg by itself a month ago, and in an omelette today: it isn't due, and the page has to say why.
        var omelette = await api.FoodAsync("Omelette", from: has.Egg.Id);
        await ServeAsync(api, 0.1, omelette.Id);
        Assert.Matches("×1 last .*, in other foods (today|yesterday), every 7 days", Tile(await browser.PageAsync("/feeding/foods"), "Egg"));
        var list = await browser.PageAsync("/feeding/foods?view=list");
        string Row(string name) => Browsing.Words(list.Split("<tr").Single(r => r.Contains($">{name}</a>", StringComparison.Ordinal)));
        Assert.Matches("Not due.*[Ii]n other foods (today|yesterday)", Row("Egg"));
        // "Never" beside "Not due" was wrong: it had been had.
        Assert.DoesNotContain("Never", Row("Milk"));
        Assert.Contains("In other foods", Row("Milk"));
        Assert.Contains("Never", Row("Leek"));
        Assert.Matches("Given once.*Had in other foods since, last (today|yesterday)", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Egg.Id}")));

        // What it was in may be deleted since. It was still had.
        using (await api.DeleteAsync($"/feeding/v1/foods/{omelette.Id}", Ct)) { }
        Assert.Contains("in Omelette", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Egg.Id}")));
    }

    [Fact]
    public async Task After_a_reaction_nothing_says_how_often_to_give_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        await ReactAsync(api, has.Pear.Id);
        foreach (var path in (string[])["foods?type=ingredient&show=reacted", "foods?view=list&show=reacted", $"foods/{has.Pear.Id}"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            Assert.Contains("Reaction recorded", page);
            Assert.DoesNotContain("every 10 days", Browsing.Words(page[page.IndexOf("id=\"main\"", StringComparison.Ordinal)..]), StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Pear", Names(await browser.PageAsync("/feeding/foods?every=10")));
        // It was given lately, which is a reason to ask of it after a reaction, and none to give it again.
        string Is(string page) => Regex.Match(page, $"<label class=\"pick\"[^>]*data-is=\"([^\"]*)\"[^>]*>\\s*<input[^>]*name=\"food_ids\" value=\"{has.Pear.Id}\"").Groups[1].Value;
        Assert.DoesNotContain("lately", Is(await browser.PageAsync("/feeding/log/solids")));
        Assert.Contains("lately", Is(await browser.PageAsync("/feeding/log/reaction")));
    }

    [Fact]
    public async Task Nothing_goes_missing_for_having_lost_what_it_was_made_of()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        // The meal's page can't call it free of allergens for only having none marked.
        var plain = await api.PostAsync<Meal>("meals", new Meal { Name = "Leek mash", Foods = { new MealFood { FoodId = has.Leek.Id } } });
        Assert.Contains("None of its foods is marked as an allergen", Browsing.Words(await browser.PageAsync($"/feeding/meals/{plain.Id}")));
        using (await api.DeleteAsync($"/feeding/v1/foods/{has.Leek.Id}", Ct)) { }
        Assert.Contains("Leek mash", Names(await browser.PageAsync("/feeding/foods?view=from")));

        // One that's an allergen itself still says which others are in it.
        await api.FoodAsync("Custard", allergen: true, from: [has.Milk.Id, has.Egg.Id]);
        Assert.Contains("Allergen, has Egg and Milk", Tile(await browser.PageAsync("/feeding/foods"), "Custard"));

        // A kind there isn't is as if it weren't said, and looking at what's deleted outlasts a filter.
        Assert.NotEmpty(Names(await browser.PageAsync("/feeding/foods?kind=99999")));
        Assert.Matches("<form method=\"get\"(?s:.*?)name=\"deleted\" value=\"true\"", await browser.PageAsync("/feeding/foods?deleted=true"));
    }

    [Fact]
    public async Task A_meal_named_as_its_food_is_isnt_taken_for_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Leek", Foods = { new MealFood { FoodId = has.Leek.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(1), TimeZone = Sydney, MealIds = { meal.Id } });
        Assert.Contains("in Leek", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Leek.Id}")));
        Assert.DoesNotContain("in Leek", Browsing.Words(await browser.PageAsync($"/feeding/meals/{meal.Id}")));
    }

    [Fact]
    public async Task Late_in_the_evening_before_and_after_the_clocks_change_is_still_that_day()
    {
        // Sydney went forward at 2 am on Sunday 4 October 2026: 11 pm the night before is 13:00 UTC, and 11 pm on the day 12:00.
        await using var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var pear = await api.FoodAsync("Pear");
        foreach (var at in (DateTime[])[new(2026, 10, 3, 13, 0, 0, DateTimeKind.Utc), new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc)])
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTime(at), TimeZone = Sydney, FoodIds = { pear.Id } });
        var said = Browsing.Words(await browser.PageAsync($"/feeding/foods/{pear.Id}"));
        Assert.Matches("Given 2 times. First (Sat 3 Oct|03/10/2026), last (Sun 4 Oct|04/10/2026)", said);
    }

    /// <summary>What's been logged since the test began.</summary>
    private static async Task<IReadOnlyList<Serving>> HadAsync(HttpClient api) =>
        [.. (await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}")).Servings.Where(s => s.Time.ToDateTime() > DateTime.UtcNow.AddHours(-1))];

    [Fact]
    public async Task One_press_logs_it_for_today_and_it_can_be_undone()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var page = await browser.PageAsync($"/feeding/foods/{has.Pear.Id}");
        var what = $"food-{has.Pear.Id}";
        Assert.Matches($"<button[^>]*form=\"log-now\"[^>]*value=\"{what}\"", page);
        // Pressed several times before the answer comes, and once more on the page that came: it was had once.
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var one = await browser.SubmitAsync(page, "log-now", ("what", what));
            return one.Headers.Location!.OriginalString;
        }));
        var had = Assert.Single(await HadAsync(api));
        Assert.Equal(("Pear", ""), (had.Name, had.Notes));
        Assert.NotEqual(MealOfDay.Unspecified, had.MealOfDay);
        // One that came just after another was saved is told so.
        Assert.All(answers, a => Assert.Matches($"/feeding/foods/{has.Pear.Id}\\?done=(logged|already)-{had.Id}$", a));
        Assert.Contains($"/feeding/foods/{has.Pear.Id}?done=logged-{had.Id}", answers);
        var after = await browser.PageAsync($"/feeding/foods/{has.Pear.Id}?done=logged-{had.Id}");
        Assert.Contains("Pear recorded, ", Browsing.Words(after));
        // It may be someone else's, with their notes: it isn't said to be this press's, nor offered to be undone.
        using (var twice = await browser.SubmitAsync(after, "log-now", ("what", what)))
        {
            Assert.Equal($"/feeding/foods/{has.Pear.Id}?done=already-{had.Id}", twice.Headers.Location!.OriginalString);
            var theirs = await browser.PageAsync(twice.Headers.Location.OriginalString);
            Assert.Contains("Pear was already recorded, ", Browsing.Words(theirs));
            Assert.DoesNotContain("undo-log", theirs);
        }

        Assert.Single(await HadAsync(api));

        using (var undone = await browser.SubmitAsync(after, "undo-log")) Assert.Equal($"/feeding/foods/{has.Pear.Id}?done=unlogged", undone.Headers.Location!.OriginalString);
        Assert.Empty(await HadAsync(api));
        // Undone already: that's what was asked for.
        using (var again = await browser.SubmitAsync(after, "undo-log")) Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Contains("Taken off again", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Pear.Id}?done=unlogged")));
        Assert.DoesNotContain("Pear recorded", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Pear.Id}?done=logged-{had.Id}")));

        // The first page come back to and pressed is a new one, and isn't answered with the one that was undone.
        using (await browser.SubmitAsync(page, "log-now", ("what", what))) { }
        Assert.NotEqual(had.Id, Assert.Single(await HadAsync(api)).Id);

        // A meal, from the drawing, goes back to it as it was.
        var drawn = await browser.PageAsync($"/feeding/foods?view=from&type=meal&open=meal-{has.Bircher.Id}");
        using var meal = await browser.SubmitAsync(drawn, "log-now", ("what", $"meal-{has.Bircher.Id}"));
        Assert.StartsWith($"/feeding/foods?view=from&type=meal&open=meal-{has.Bircher.Id}&done=logged-meal-", meal.Headers.Location!.OriginalString);
        Assert.Contains(await HadAsync(api), s => s.Name == "Bircher" && s.Foods.Count == 2);
        foreach (var nonsense in (string[])["", "food-99999", "pear", "meal-x"])
        {
            using var none = await browser.SubmitAsync(drawn, "log-now", ("what", nonsense));
            Assert.EndsWith("done=gone", none.Headers.Location!.OriginalString);
        }

        Assert.Equal(2, (await HadAsync(api)).Count);
    }

    [Fact]
    public async Task What_was_reacted_to_isnt_logged_in_one_press_nor_anything_made_from_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        // Open since before the reaction, so the button was there.
        var before = await browser.PageAsync($"/feeding/foods/{has.Yoghurt.Id}");
        await ReactAsync(api, has.Milk.Id);
        foreach (var what in (string[])[$"food-{has.Milk.Id}", $"food-{has.Yoghurt.Id}", $"meal-{has.Bircher.Id}"])
        {
            using var refused = await browser.SubmitAsync(before, "log-now", ("what", what));
            Assert.Equal($"/feeding/foods/{has.Yoghurt.Id}?done=reacted", refused.Headers.Location!.OriginalString);
            var (kind, id) = (what[..4] == "food" ? "foods" : "meals", what[5..]);
            foreach (var path in (string[])[$"{kind}/{id}", $"foods?view=from&open={what}"])
            {
                var page = await browser.PageAsync("/feeding/" + path);
                Assert.Contains("Ask your doctor before giving it again", Browsing.Words(page));
                Assert.DoesNotContain("form=\"log-now\"", page);
                Assert.DoesNotContain("href=\"/feeding/log/solids", page[page.IndexOf("id=\"main\"", StringComparison.Ordinal)..]);
            }
        }

        Assert.Empty(await HadAsync(api));
        Assert.Contains("wasn't logged", Browsing.Words(await browser.PageAsync($"/feeding/foods/{has.Yoghurt.Id}?done=reacted")));
    }

    [Fact]
    public async Task Whats_made_from_what_is_drawn_with_each_a_link_to_its_details()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        static string Drawing(string page) => Regex.Match(page, "<svg class=\"web\".*?</svg>", RegexOptions.Singleline).Value;
        static List<string> Nodes(string drawing, string like = "") => [.. Regex.Matches(drawing, "<a [^>]*class=\"node([^\"]*)\"[^>]*data-find=\"([^\"]*)\"").Where(m => m.Groups[1].Value.Contains(like, StringComparison.Ordinal)).Select(m => m.Groups[2].Value.Split(" ")[0]).Order()];
        static int Links(string drawing, string like) => Regex.Matches(drawing, "<path class=\"edge([^\"]*)\"").Count(m => m.Groups[1].Value.Contains(like, StringComparison.Ordinal));
        var all = await browser.PageAsync("/feeding/foods?view=from");
        var drawing = Drawing(all);
        Assert.Equal(["Bircher", "Egg", "Greek", "Leek", "Milk", "Pear"], Nodes(drawing));
        // Milk to yoghurt, and yoghurt and pear to the meal.
        Assert.Equal((3, 2), (Links(drawing, ""), Links(drawing, "meal")));
        Assert.Contains("5 foods, 1 meal, 3 links", Browsing.Words(all));
        // In words for whoever can't see the shape.
        Assert.Matches("aria-label=\"Egg: Overdue, allergen\"", drawing);
        Assert.Matches("aria-label=\"Bircher: meal, [^\"]*has Milk, 2 foods in it\"", drawing);
        Assert.Empty(Nodes(drawing, "dim"));

        // What a filter leaves out keeps its place, dimmed.
        var some = Drawing(await browser.PageAsync("/feeding/foods?view=from&type=meal"));
        Assert.Equal(["Egg", "Greek", "Leek", "Milk", "Pear"], Nodes(some, "dim"));
        Assert.Equal(Regex.Matches(drawing, "<rect [^>]*>").Select(m => m.Value), Regex.Matches(some, "<rect [^>]*>").Select(m => m.Value));

        // Pressed: its links are lit, the rest fade, and its details open.
        var open = await browser.PageAsync($"/feeding/foods?view=from&open=food-{has.Yoghurt.Id}");
        Assert.Equal((2, 1), (Links(Drawing(open), "lit"), Links(Drawing(open), "dim")));
        Assert.Matches("Greek yoghurt.*Given once|Greek yoghurt.*Not given by itself", Browsing.Words(open[open.IndexOf("id=\"live-of\"", StringComparison.Ordinal)..]));
        Assert.Contains($"href=\"/feeding/foods/{has.Yoghurt.Id}?list=view%3Dfrom", open);
        foreach (var nonsense in (string[])["food-99999", "yoghurt", "%22%3E"]) Assert.Equal(0, Links(Drawing(await browser.PageAsync("/feeding/foods?view=from&open=" + nonsense)), "lit"));

        // Each made from the other, and a name longer than its box.
        await api.FoodAsync("Slow-cooked beef & sweet potato mash", from: has.Leek.Id);
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            db.Add(new Feeding.Models.Solids.SolidFoodHierarchy { ParentId = has.Yoghurt.Id, ChildId = has.Milk.Id });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(7, Nodes(Drawing(await browser.PageAsync("/feeding/foods?view=from"))).Count);
    }

    [Fact]
    public async Task The_list_says_which_are_ingredients_and_opens_a_meal_to_whats_in_it()
    {
        var (app, browser, _, has) = await OpenAsync();
        await using var _a = app;
        var list = await browser.PageAsync("/feeding/foods?view=list");
        string Row(string name) => list.Split("<tr").Single(r => r.Contains($">{name}</a></", StringComparison.Ordinal) || r.Contains($"class=\"fname\" href=\"/feeding/meals/{has.Bircher.Id}?list=view%3Dlist\"", StringComparison.Ordinal) && name == "Bircher");
        Assert.Matches("Ingredient, every 10 days", Browsing.Words(list));
        Assert.Matches("Meal, 2 foods", Browsing.Words(Row("Bircher")));
        Assert.Contains($"href=\"/feeding/foods/{has.Yoghurt.Id}?list=view%3Dlist\"", Row("Bircher"));
        Assert.Contains("6 of 6: 5 foods, 1 meal", Browsing.Words(list));
        Assert.Contains("1 of 6: 0 foods, 1 meal", Browsing.Words(await browser.PageAsync("/feeding/foods?type=meal")));
    }
}
