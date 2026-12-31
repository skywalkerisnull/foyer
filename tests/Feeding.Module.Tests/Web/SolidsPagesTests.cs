using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Tests.Web;

public class SolidsPagesTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static async Task<List<Serving>> ServedAsync(HttpClient api) => [.. (await api.GetAsync<ListServingsResponse>($"servings?first={Today.AddDays(-60):yyyy-MM-dd}&last={Today:yyyy-MM-dd}")).Servings];
    private static Task<CreateServingsResponse> ServeAsync(HttpClient api, double hoursAgo, params int[] foods) =>
        api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hoursAgo), TimeZone = Sydney, FoodIds = { foods } });
    private static Task<PlannedMeal> PlanAsync(HttpClient api, int daysAhead, MealOfDay meal, params int[] foods) =>
        api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{Today.AddDays(daysAhead):yyyy-MM-dd}", MealOfDay = meal, Items = { foods.Select(f => new PlannedItem { FoodId = f }) }, EvenIfReacted = { foods } });
    private static string Box(string page, string name, int value) => Regex.Match(page, $"<label[^>]*>\\s*<input type=\"checkbox\" name=\"{name}\" value=\"{value}\".*?</label>", RegexOptions.Singleline).Value;

    [Fact]
    public async Task A_sitting_is_logged_from_whats_planned_and_whats_new()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, egg, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        await PlanAsync(api, 0, MealOfDay.Lunch, egg.Id);
        await ServeAsync(api, 48, pear.Id);
        var page = await browser.PageAsync("/feeding/log/solids");
        // What's likeliest is first, and nothing is there twice.
        Assert.Matches("(?s)Planned for today.*Egg.*Lately.*Pear.*Meals.*Porridge.*Oats", page);
        Assert.Single(Regex.Matches(page, $"name=\"food_ids\" value=\"{egg.Id}\""));
        using var none = await browser.SubmitAsync(page, "log-solids");
        Assert.Matches("id=\"food_ids-error\"[^>]*>Choose what was eaten", await none.Content.ReadAsStringAsync(Ct));

        using var saved = await browser.SubmitAsync(page, "log-solids", ("food_ids", $"{pear.Id},{egg.Id}"), ("meal_ids", $"{porridge.Id}"), ("new_food", "Kiwi"), ("new_allergen", "true"), ("meal_of_day", "2"), ("notes", "All of it"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var today = (await ServedAsync(api)).Where(s => s.Date == $"{Today:yyyy-MM-dd}").ToList();
        Assert.Equal(["Egg", "Kiwi", "Pear", "Porridge"], today.Select(s => s.Name));
        Assert.All(today, s => Assert.Equal((MealOfDay.Lunch, "All of it"), (s.MealOfDay, s.Notes)));
        Assert.True((await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Kiwi").Allergen);

        // The same from the panel in today, which then says so.
        using var piece = await browser.PieceAsync(HttpMethod.Get, "/feeding/log/solids/panel", "/feeding/today");
        var (_, fields) = Browsing.Form(await piece.Content.ReadAsStringAsync(Ct), "log-solids", ("food_ids", $"{pear.Id}"));
        using var again = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/solids/panel", "/feeding/today", fields);
        Assert.Contains("Pear recorded", again.Headers.GetValues("HX-Trigger").Single());
    }

    [Fact]
    public async Task The_week_by_food_and_day_is_one_tap_from_logging()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, milk, pear, leek) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Milk", allergen: true), await api.FoodAsync("Pear"), await api.FoodAsync("Leek"));
        var omelette = await api.FoodAsync("Omelette", from: egg.Id);
        var custard = await api.PostAsync<Meal>("meals", new Meal { Name = "Custard", Foods = { new MealFood { FoodId = milk.Id } } });
        async Task GiveAsync(int daysAgo, int[] foods, params int[] meals) => await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest
            { Time = LocalTimes.StartOf(Today.AddDays(-daysAgo), TimeZoneInfo.FindSystemTimeZoneById(Sydney)).AddSeconds(1).ToTimestamp(), TimeZone = Sydney, FoodIds = { foods }, MealIds = { meals } });
        await GiveAsync(2, [omelette.Id]);
        await GiveAsync(1, [pear.Id], custard.Id);
        string Date(int daysAgo) => $"{Today.AddDays(-daysAgo):yyyy-MM-dd}";
        string Row(string html, int food) => Regex.Match(html, $"<tr data-food=\"{food}\".*?</tr>", RegexOptions.Singleline).Value;
        IEnumerable<string> Given(string row) => Regex.Matches(row, "data-day=\"([\\d-]+)\" data-given").Select(m => m.Groups[1].Value);

        var page = await browser.PageAsync("/feeding/solids");
        // Egg was had in the omelette, and milk in the custard. What it's made into has a row of its own, after them.
        Assert.Equal([Date(2)], Given(Row(page, egg.Id)));
        Assert.Equal([Date(1)], Given(Row(page, milk.Id)));
        Assert.Equal([Date(1)], Given(Row(page, pear.Id)));
        Assert.Equal([Date(2)], Given(Row(page, omelette.Id)));
        Assert.Empty(Given(Row(page, leek.Id)));
        Assert.Equal(7, Regex.Count(Row(page, egg.Id), "data-day="));
        // What was never had comes last.
        Assert.True(page.IndexOf($"data-food=\"{leek.Id}\"", StringComparison.Ordinal) > page.IndexOf("Other foods", StringComparison.Ordinal));

        // An empty day leads to the form with both filled in.
        var to = $"/feeding/log/solids?food={egg.Id}&date={Date(4)}";
        Assert.Contains($"href=\"{to.Replace("&", "&amp;", StringComparison.Ordinal)}\"", Row(page, egg.Id));
        var form = await browser.PageAsync(to);
        Assert.Contains("checked", Box(form, "food_ids", egg.Id));
        Assert.Contains($"name=\"date\" value=\"{Date(4)}\"", form);
        using var saved = await browser.SubmitAsync(form, "log-solids");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([Date(2), Date(4)], Given(Row(await browser.PageAsync("/feeding/solids"), egg.Id)));
        // The same in the sheet; and nonsense is as if it weren't said.
        using var piece = await browser.PieceAsync(HttpMethod.Get, to.Replace("solids?", "solids/panel?", StringComparison.Ordinal), "/feeding/solids");
        Assert.Contains($"value=\"{Date(4)}\"", await piece.Content.ReadAsStringAsync(Ct));
        Assert.Contains($"name=\"date\" value=\"{Date(0)}\"", await browser.PageAsync("/feeding/log/solids?food=99999&date=2999-01-01"));

        // Nothing here offers what was reacted to.
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Moderate, FoodIds = { omelette.Id } });
        var after = Row(await browser.PageAsync("/feeding/solids"), egg.Id);
        Assert.Contains("Reaction recorded", after);
        Assert.DoesNotContain("/log/solids", after);
    }

    [Fact]
    public async Task Whats_been_reacted_to_is_said_everywhere_and_never_due()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, milk) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Milk", allergen: true));
        var omelette = await api.FoodAsync("Omelette", from: egg.Id);
        await ServeAsync(api, 24 * 30, omelette.Id, milk.Id);
        var before = Browsing.Words(await browser.PageAsync("/feeding/today"));
        Assert.Matches("Egg.{0,40}Overdue", before);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Moderate, FoodIds = { omelette.Id } });
        foreach (var at in (string[])["today", "solids"])
        {
            var words = Browsing.Words(await browser.PageAsync("/feeding/" + at));
            Assert.Matches("Milk.{0,40}Overdue", words);
            if (at == "solids") Assert.DoesNotMatch("Egg.{0,40}(Overdue|Due)", words);
        }

        // Every allergen is on Today, so each is asked of its own.
        var today = await browser.PageAsync("/feeding/today");
        Assert.Matches($"id=\"allergen-{egg.Id}\"[^>]*data-state=\"reacted\"", today);
        Assert.Matches($"id=\"allergen-{milk.Id}\"[^>]*data-state=\"overdue\"", today);
        Assert.DoesNotMatch("Overdue(?: |, |and )*[^.]*Egg", Browsing.Words(System.Text.RegularExpressions.Regex.Match(today, "class=\"late-foods\".*?</a>", System.Text.RegularExpressions.RegexOptions.Singleline).Value));

        Assert.Contains("Reaction recorded. Ask your doctor before giving it again", Browsing.Words(await browser.PageAsync("/feeding/solids")));
        Assert.Contains("ASCIA suggests at least once a week", Browsing.Words(await browser.PageAsync("/feeding/solids")));
        await PlanAsync(api, 1, MealOfDay.Lunch, omelette.Id);
        Assert.Contains("Reaction recorded", Browsing.Words(await browser.PageAsync("/feeding/solids/plan")));
        Assert.Contains("Reaction recorded", Browsing.Words(Box(await browser.PageAsync("/feeding/log/solids"), "food_ids", omelette.Id)));
    }

    [Fact]
    public async Task What_was_eaten_is_changed_from_the_timeline_deleted_and_put_back()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var oats = await api.FoodAsync("Oats");
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(1), TimeZone = Sydney, FoodIds = { oats.Id }, MealIds = { porridge.Id }, MealOfDay = MealOfDay.Lunch });
        foreach (var serving in await ServedAsync(api))
        {
            var kind = serving.HasMealId ? "meal" : "solids";
            var at = $"/feeding/timeline/{kind}/{serving.Id[5..]}";
            Assert.Contains($"href=\"{at}?", await browser.PageAsync("/feeding/timeline?view=list"));
            // Eaten with another, it opens the two of them unless it's asked for alone.
            var page = await browser.PageAsync(at + "?alone=true");
            Assert.Contains("Oats", Browsing.Words(page));
            using var saved = await browser.SubmitAsync(page, "log-solids", ("meal_of_day", "3"), ("notes", "Half"));
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            var now = await api.GetAsync<Serving>($"servings/{serving.Id}");
            Assert.Equal((MealOfDay.Dinner, "Half", serving.Time), (now.MealOfDay, now.Notes, now.Time));
            using var gone = await browser.SubmitAsync(await browser.PageAsync(at + "?alone=true"), "delete");
            Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"servings/{serving.Id}"));
            using var back = await browser.SubmitAsync(await browser.PageAsync(gone.Headers.Location!.OriginalString), "undo");
            Assert.Equal(serving.Name, (await api.GetAsync<Serving>($"servings/{serving.Id}")).Name);
        }
    }

    [Fact]
    public async Task A_reaction_says_when_to_phone_000_first_and_two_changes_to_its_foods_are_both_kept()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, ham, pear) = (await api.FoodAsync("Egg"), await api.FoodAsync("Ham"), await api.FoodAsync("Pear"));
        var page = await browser.PageAsync("/feeding/log/reaction");
        Assert.True(page.IndexOf("Phone 000", StringComparison.Ordinal) is > 0 and var first && first < page.IndexOf("value=\"log-reaction\"", StringComparison.Ordinal));
        using var none = await browser.SubmitAsync(page, "log-reaction");
        var wrong = await none.Content.ReadAsStringAsync(Ct);
        Assert.Matches("id=\"description-error\"[^>]*>Say what you saw", wrong);
        Assert.Matches("id=\"severity-error\"[^>]*>Say how bad", wrong);
        using var saved = await browser.SubmitAsync(page, "log-reaction", ("severity", "2"), ("description", "Hives"), ("food_ids", $"{egg.Id},{ham.Id}"));
        var made = Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions);
        Assert.Contains("Hives", Browsing.Words(await browser.PageAsync("/feeding/reactions")));

        var mine = await browser.PageAsync($"/feeding/timeline/reaction/{made.Id}");
        // Meanwhile someone says it wasn't the ham.
        made.FoodIds.Remove(ham.Id);
        await api.PutAsync<Reaction>($"reactions/{made.Id}?time_zone={Sydney}", made);
        using var clash = await browser.SubmitAsync(mine, "log-reaction", ("food_ids", $"{egg.Id},{ham.Id},{pear.Id}"));
        var shown = await clash.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This changed while you had it open", shown);
        Assert.Matches("(?s)<td>Egg</td>\\s*<td>Egg, Pear</td>", shown);
        using var after = await browser.SubmitAsync(shown, "log-reaction");
        Assert.Equal(["Egg", "Pear"], (await api.GetAsync<Reaction>($"reactions/{made.Id}")).Foods.Select(f => f.Name));
    }

    [Fact]
    public async Task Foods_are_listed_added_changed_deleted_and_put_back()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var egg = await api.FoodAsync("Egg", allergen: true);
        using var none = await browser.SubmitAsync(await browser.PageAsync("/feeding/foods/new"), "food");
        Assert.Matches("id=\"name-error\"[^>]*>Enter a name", await none.Content.ReadAsStringAsync(Ct));
        using var added = await browser.SubmitAsync(await browser.PageAsync("/feeding/foods/new"), "food", ("name", "Omelette"), ("food_ids", $"{egg.Id}"), ("every_days", "3"));
        var omelette = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Omelette");
        Assert.Equal((3, FoodTier.Food, false), (omelette.EveryDays, omelette.Tier, omelette.Allergen));
        Assert.Equal([egg.Id], omelette.MadeFrom);
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = omelette.Id } } });
        await ServeAsync(api, 1, omelette.Id);

        var page = await browser.PageAsync($"/feeding/foods/{omelette.Id}");
        Assert.Contains($"href=\"/feeding/foods/{egg.Id}\"", page);
        Assert.Contains($"href=\"/feeding/meals/{brunch.Id}\"", page);
        Assert.Contains("Given once", Browsing.Words(page));
        Assert.Contains($"href=\"/feeding/foods/{omelette.Id}\"", await browser.PageAsync($"/feeding/foods/{egg.Id}"));
        using var saved = await browser.SubmitAsync(page, "food", ("food_ids", null), ("allergen", "true"), ("every_days", ""));
        Assert.EndsWith("/feeding/foods?done=saved", saved.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var now = await api.GetAsync<Food>($"foods/{omelette.Id}");
        Assert.Equal((0, true, false), (now.MadeFrom.Count, now.Allergen, now.HasEveryDays));

        using var gone = await browser.SubmitAsync(await browser.PageAsync($"/feeding/foods/{omelette.Id}"), "delete");
        Assert.DoesNotContain($"href=\"/feeding/foods/{omelette.Id}\"", await browser.PageAsync("/feeding/foods"));
        using var back = await browser.SubmitAsync(await browser.PageAsync(gone.Headers.Location!.OriginalString), "undo");
        Assert.Contains("Omelette", Browsing.Words(await browser.PageAsync("/feeding/foods")));
        using var found = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "omel"));
        Assert.Contains("/feeding/foods/" + omelette.Id, await found.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_meal_is_made_with_how_much_of_each()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (oats, milk, pear) = (await api.FoodAsync("Oats"), await api.FoodAsync("Milk"), await api.FoodAsync("Pear"));
        using var none = await browser.SubmitAsync(await browser.PageAsync("/feeding/meals/new"), "recipe", ("name", "Porridge"));
        Assert.Matches("id=\"food_ids-error\"[^>]*>Choose at least one food", await none.Content.ReadAsStringAsync(Ct));
        using var added = await browser.SubmitAsync(await browser.PageAsync("/feeding/meals/new"), "recipe", ("name", "Porridge"), ("food_ids", $"{oats.Id},{milk.Id}"));
        var meal = Assert.Single((await api.GetAsync<ListMealsResponse>("meals")).Meals);
        using var saved = await browser.SubmitAsync(await browser.PageAsync($"/feeding/meals/{meal.Id}"), "recipe", ("food_ids", $"{oats.Id},{pear.Id}"), ($"amount_{oats.Id}", "2 spoons"));
        Assert.Equal([("Oats", "2 spoons"), ("Pear", "")], (await api.GetAsync<Meal>($"meals/{meal.Id}")).Foods.Select(f => (f.Name, f.Amount)));
        Assert.Contains("Oats, Pear", Browsing.Words(await browser.PageAsync("/feeding/foods")));
        using var gone = await browser.SubmitAsync(await browser.PageAsync($"/feeding/meals/{meal.Id}"), "delete");
        using var back = await browser.SubmitAsync(await browser.PageAsync(gone.Headers.Location!.OriginalString), "undo");
        Assert.Single((await api.GetAsync<ListMealsResponse>("meals")).Meals);
    }

    [Fact]
    public async Task The_plan_is_set_a_meal_at_a_time_and_todays_is_on_today()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, pear, ham) = (await api.FoodAsync("Egg"), await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var at = $"/feeding/solids/plan/{Today:yyyy-MM-dd}/dinner";
        Assert.Contains($"href=\"{at}\"", await browser.PageAsync("/feeding/solids/plan"));
        var page = await browser.PageAsync(at);
        using var saved = await browser.SubmitAsync(page, "plan", ("food_ids", $"{egg.Id}"));
        Assert.EndsWith("/feeding/solids/plan?done=saved", saved.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Matches("Today, dinner.{0,20}Egg", Browsing.Words(await browser.PageAsync("/feeding/today")));

        // Someone else had it open from before there was anything.
        using var clash = await browser.SubmitAsync(page, "plan", ("food_ids", $"{pear.Id}"));
        var shown = await clash.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This changed while you had it open", shown);
        using var both = await browser.SubmitAsync(shown, "plan");
        var planned = Assert.Single((await api.GetAsync<ListPlannedMealsResponse>($"plans?first={Today:yyyy-MM-dd}&last={Today:yyyy-MM-dd}")).PlannedMeals);
        Assert.Equal(["Egg", "Pear"], planned.Items.Select(i => i.Name));

        await ServeAsync(api, 0, egg.Id, pear.Id);
        Assert.DoesNotContain("Today, dinner", Browsing.Words(await browser.PageAsync("/feeding/today")));
        foreach (var bad in (string[])[$"/feeding/solids/plan/{Today:yyyy-MM-dd}/brunch", "/feeding/solids/plan/2026-13-01/lunch", "/feeding/foods/999", "/feeding/meals/999"])
        {
            using var answer = await browser.GetAsync(bad, Ct);
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        }
    }

    [Fact]
    public async Task The_week_is_shown_by_day_and_meal()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.Contains("Nothing eaten yet", Browsing.Words(await browser.PageAsync("/feeding/solids")));
        var (egg, pear) = (await api.FoodAsync("Egg"), await api.FoodAsync("Pear"));
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(24), TimeZone = Sydney, FoodIds = { egg.Id, pear.Id }, MealOfDay = MealOfDay.Lunch });
        Assert.Matches("Yesterday.{0,30}Lunch.{0,30}Egg.{0,10}Pear", Browsing.Words(await browser.PageAsync("/feeding/solids")));
    }
}
