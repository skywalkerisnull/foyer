using System.Net;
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

    [Fact]
    public async Task Each_card_says_how_often_and_when_and_leads_to_logging_it()
    {
        var (app, browser, api, has) = await OpenAsync();
        await using var _ = app;
        var page = await browser.PageAsync("/feeding/foods");
        Assert.Matches("×3.*last .*every 10 days", Tile(page, "Pear"));
        Assert.Matches("Allergen.*Dairy.*×0.*in other foods", Tile(page, "Milk"));
        // The kind is the milk's.
        Assert.Matches("Has Milk.*Dairy.*×1", Tile(page, "Greek yoghurt"));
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
}
