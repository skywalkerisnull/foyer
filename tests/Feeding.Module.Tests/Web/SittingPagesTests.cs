using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

public class SittingPagesTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static async Task<List<Serving>> ServeAsync(HttpClient api, double hoursAgo, int[] foods, params int[] meals) =>
        [.. (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hoursAgo), TimeZone = Sydney, MealOfDay = MealOfDay.Lunch, FoodIds = { foods }, MealIds = { meals } })).Servings];
    private static string Plain(string html) => WebUtility.HtmlDecode(html);
    private static async Task<IEnumerable<string>> EatenAsync(HttpClient api, string id) => (await api.GetAsync<Sitting>($"sittings/{id}")).Servings.Select(s => s.Name).Order();

    [Fact]
    public async Task A_sitting_is_changed_from_the_solids_page_and_what_was_taken_off_is_put_back()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, ham, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        var made = await ServeAsync(api, 1, [pear.Id, ham.Id], porridge.Id);
        var link = Regex.Match(await browser.PageAsync("/feeding/solids"), "href=\"(/feeding/solids/sitting/[a-z0-9-]+)\"").Groups[1].Value;
        Assert.Contains(link[(link.LastIndexOf('/') + 1)..], made.Select(s => s.Id));
        var page = await browser.PageAsync(link);
        Assert.Matches("(?s)Eaten then.*Porridge.*Ham.*Pear", page);
        Assert.Contains("Porridge had Oats.", Browsing.Words(page));

        // Nothing left in it isn't a way to delete it.
        using var none = await browser.SubmitAsync(page, "sitting", ("food_ids", null), ("meal_ids", null));
        Assert.Contains("Choose what was eaten, or delete it", await none.Content.ReadAsStringAsync(Ct));
        // Ham was a mistake, and there was kiwi.
        using var saved = await browser.SubmitAsync(page, "sitting", ("food_ids", $"{pear.Id}"), ("new_food", "Kiwi"), ("notes", "Half"), ("meal_of_day", "3"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var pears = made.Single(s => s.Name == "Pear").Id;
        var now = await api.GetAsync<Sitting>($"sittings/{pears}");
        Assert.Equal(["Kiwi", "Pear", "Porridge"], now.Servings.Select(s => s.Name).Order());
        // To the second, though the box has only minutes.
        Assert.All(now.Servings, s => Assert.Equal((MealOfDay.Dinner, "Half", made[0].Time), (s.MealOfDay, s.Notes, s.Time)));
        var after = await browser.PageAsync(saved.Headers.Location!.OriginalString);
        Assert.Contains("Saved, with less in it", after);
        using var back = await browser.SubmitAsync(after, "undo");
        Assert.Contains("Restored", await browser.PageAsync(back.Headers.Location!.OriginalString));
        Assert.Equal(["Ham", "Kiwi", "Pear", "Porridge"], await EatenAsync(api, pears));

        // Pressed twice, the second ends in the same place.
        page = await browser.PageAsync(link);
        foreach (var __ in Enumerable.Range(0, 2))
        {
            using var gone = await browser.SubmitAsync(page, "delete");
            Assert.EndsWith("?done=gone-" + link[(link.LastIndexOf('/') + 1)..], gone.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"sittings/{pears}"));
        using var late = await browser.SubmitAsync(page, "sitting", ("notes", "Late"));
        Assert.Contains("This was deleted while you had it open", await late.Content.ReadAsStringAsync(Ct));
        using var undone = await browser.SubmitAsync(await browser.PageAsync("/feeding/solids?done=gone-" + pears), "undo");
        Assert.Equal(["Ham", "Kiwi", "Pear", "Porridge"], await EatenAsync(api, pears));
        Assert.DoesNotContain("value=\"undo\"", await browser.PageAsync("/feeding/solids?done=gone-nonsense"));
        using var missing = await browser.GetAsync("/feeding/solids/sitting/food-999", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Two_changes_to_one_sitting_are_put_together_and_save_pressed_twice_is_once()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, ham, egg) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"), await api.FoodAsync("Egg"));
        var id = (await ServeAsync(api, 1, [pear.Id, ham.Id]))[0].Id;
        var mine = await browser.PageAsync("/feeding/solids/sitting/" + id);
        var theirs = await browser.PageAsync("/feeding/solids/sitting/" + id);
        using var first = await browser.SubmitAsync(theirs, "sitting", ("food_ids", $"{pear.Id}"), ("new_food", "Kiwi"));
        using var twice = await browser.SubmitAsync(theirs, "sitting", ("food_ids", $"{pear.Id}"), ("new_food", "Kiwi"));
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (first.StatusCode, twice.StatusCode));
        Assert.Equal(["Kiwi", "Pear"], await EatenAsync(api, id));

        using var clash = await browser.SubmitAsync(mine, "sitting", ("food_ids", $"{pear.Id},{ham.Id},{egg.Id}"), ("notes", "Mine"));
        var shown = await clash.Content.ReadAsStringAsync(Ct);
        Assert.Contains("This changed while you had it open", shown);
        // They took the ham off, and that wasn't touched here.
        Assert.Matches("(?s)<td>Kiwi, Pear</td>\\s*<td>Egg, Kiwi, Pear</td>", shown);
        using var both = await browser.SubmitAsync(shown, "sitting");
        Assert.Equal(HttpStatusCode.Redirect, both.StatusCode);
        Assert.Equal(["Egg", "Kiwi", "Pear"], await EatenAsync(api, id));
    }

    [Fact]
    public async Task Notes_of_their_own_are_kept_unless_some_are_written_for_all()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await ServeAsync(api, 1, [(await api.FoodAsync("Pear")).Id, (await api.FoodAsync("Ham")).Id]);
        made[0].Notes = "Ripe";
        await api.PutAsync<Serving>($"servings/{made[0].Id}?time_zone={Sydney}", made[0]);
        var page = await browser.PageAsync("/feeding/solids/sitting/" + made[1].Id);
        Assert.Contains("Each has notes of its own", page);
        using var saved = await browser.SubmitAsync(page, "sitting", ("meal_of_day", "4"));
        var now = await api.GetAsync<Sitting>($"sittings/{made[0].Id}");
        Assert.Equal((MealOfDay.Snack, false), (now.MealOfDay, now.HasNotes));
        using var all = await browser.SubmitAsync(await browser.PageAsync("/feeding/solids/sitting/" + made[1].Id), "sitting", ("notes", "Both"));
        Assert.Equal("Both", (await api.GetAsync<Sitting>($"sittings/{made[0].Id}")).Notes);
    }

    [Fact]
    public async Task A_reaction_starts_from_what_was_eaten_with_its_time()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, ham, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id }, new MealFood { FoodId = ham.Id } } });
        var made = await ServeAsync(api, 26, [pear.Id], porridge.Id);
        var pears = made.Single(s => !s.HasMealId).Id;
        var when = LocalTimes.ToLocal(made[0].Time.ToDateTime(), TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        var at = $"date={when:yyyy-MM-dd}&time={when:HH:mm}";
        string One(params int[] foods) => $"/feeding/log/reaction?{string.Concat(foods.Order().Select(f => $"food={f}&"))}{at}";

        var solids = Plain(await browser.PageAsync("/feeding/solids"));
        Assert.Contains($"href=\"{One(pear.Id)}\"", solids);
        Assert.Contains("Log a reaction to Pear", solids);
        Assert.Contains($"href=\"{One(pear.Id)}\"", Plain(await browser.PageAsync($"/feeding/timeline/solids/{pears[5..]}?alone=true")));
        Assert.Contains("Eaten with Porridge", Browsing.Words(await browser.PageAsync($"/feeding/timeline/solids/{pears[5..]}?alone=true")));
        // From the sitting it may have been any of it, a meal's foods too.
        var link = Regex.Match(Plain(Browsing.Inside(await browser.PageAsync("/feeding/solids/sitting/" + pears))), "href=\"(/feeding/log/reaction[^\"]*)\"").Groups[1].Value;
        Assert.EndsWith(at, link, StringComparison.Ordinal);
        Assert.Equal(new[] { pear.Id, ham.Id, oats.Id }.Order(), Regex.Matches(link, @"food=(\d+)").Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Order());

        using var saved = await browser.SubmitAsync(await browser.PageAsync(link), "log-reaction", ("severity", "1"), ("description", "Hives"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var reaction = Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions);
        Assert.Equal(["Ham", "Oats", "Pear"], reaction.Foods.Select(f => f.Name));
        Assert.Equal(when.ToString("yyyy-MM-dd HH:mm"), LocalTimes.ToLocal(reaction.Time.ToDateTime(), TimeZoneInfo.FindSystemTimeZoneById(Sydney)).ToString("yyyy-MM-dd HH:mm"));
        Assert.Contains("1 reaction recorded", Browsing.Words(await browser.PageAsync("/feeding/reactions")));
        // It's said where the sitting is changed, and taking the food off leaves it.
        var page = await browser.PageAsync("/feeding/solids/sitting/" + pears);
        Assert.Contains("It stays, whatever is changed here", page);
        using var less = await browser.SubmitAsync(page, "sitting", ("food_ids", null));
        Assert.Equal(["Ham", "Oats", "Pear"], Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions).Foods.Select(f => f.Name));
        // It isn't offered among what was had lately.
        Assert.DoesNotContain(">Lately<", await browser.PageAsync("/feeding/log/solids"));

        // The same in the sheet. A sitting of long ago has its own day; nonsense is as if it weren't said.
        using var piece = await browser.PieceAsync(HttpMethod.Get, link.Replace("reaction?", "reaction/panel?", StringComparison.Ordinal), "/feeding/solids");
        Assert.Contains($"name=\"time\" value=\"{when:HH:mm}\"", await piece.Content.ReadAsStringAsync(Ct));
        Assert.Contains("name=\"date\" value=\"2025-01-02\"", await browser.PageAsync("/feeding/log/reaction?date=2025-01-02&time=09:30"));
        Assert.DoesNotContain("value=\"09:3\"", await browser.PageAsync("/feeding/log/reaction?date=2999-01-02&time=09:3"));
    }

    /// <summary>A tap on a past day in today's app's grid keeps that day, with the time it was then.</summary>
    [Fact]
    public async Task What_was_put_down_for_a_past_day_stays_on_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(Sydney);
        var at = Rest.Ago(1).ToDateTime();
        var day = LocalTimes.DayOf(at, zone).AddDays(-2);
        var (egg, pear) = (await api.FoodAsync("Egg"), await api.FoodAsync("Pear"));
        int eggs, pears;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var rows = new[] { (egg.Id, at), (pear.Id, at.AddSeconds(7)) }.Select(f => db.SolidFoodLogs.Add(new() { FoodId = f.Id, LogDate = day, LoggedAt = f.Item2 }).Entity).ToList();
            await db.SaveChangesAsync(Ct);
            (eggs, pears) = (rows[0].Id, rows[1].Id);
        }

        // A reaction to it was that day too.
        var link = $"food={egg.Id}&date={day:yyyy-MM-dd}&";
        Assert.Contains(link, Plain(await browser.PageAsync("/feeding/solids")));
        Assert.Contains(link, Plain(await browser.PageAsync($"/feeding/timeline/solids/{eggs}?alone=true")));
        // At a time nobody wrote down, so it's asked for.
        var asked = Regex.Match(Plain(Browsing.Inside(await browser.PageAsync("/feeding/solids/sitting/food-" + eggs))), "href=\"(/feeding/log/reaction[^\"]*)\"").Groups[1].Value;
        var form = await browser.PageAsync(asked);
        Assert.Contains($"name=\"date\" value=\"{day:yyyy-MM-dd}\"", form);
        Assert.Contains("name=\"time\" value=\"\"", form);
        using var untimed = await browser.SubmitAsync(form, "log-reaction", ("severity", "1"), ("description", "Hives"));
        Assert.Equal(HttpStatusCode.OK, untimed.StatusCode);
        Assert.Empty((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions);
        foreach (var (address, sent, id) in (ValueTuple<string, string, int>[])[($"/feeding/solids/sitting/food-{eggs}", "sitting", eggs), ($"/feeding/timeline/solids/{pears}?alone=true", "log-solids", pears)])
        {
            Task<Serving> NowAsync() => api.GetAsync<Serving>($"servings/food-{id}");
            var was = await NowAsync();
            var page = await browser.PageAsync(address);
            Assert.Contains($"name=\"date\" value=\"{day:yyyy-MM-dd}\"", page);
            using var noted = await browser.SubmitAsync(page, sent, ("notes", "Half"));
            var now = await NowAsync();
            Assert.Equal(("Half", was.Date, was.Time), (now.Notes, now.Date, now.Time));
            using var timed = await browser.SubmitAsync(await browser.PageAsync(address), sent, ("time", "12:05"));
            now = await NowAsync();
            Assert.Equal(($"{day:yyyy-MM-dd}", $"{day:yyyy-MM-dd} 12:05"), (now.Date, $"{LocalTimes.ToLocal(now.Time.ToDateTime(), zone):yyyy-MM-dd HH:mm}"));
        }
    }

    [Fact]
    public async Task A_reaction_can_be_to_a_food_thats_been_deleted_since()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var egg = await api.FoodAsync("Egg", allergen: true);
        var id = (await ServeAsync(api, 2, [egg.Id]))[0].Id;
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{egg.Id}");
        var page = await browser.PageAsync("/feeding/solids/sitting/" + id);
        var link = Regex.Match(Plain(Browsing.Inside(page)), "href=\"(/feeding/log/reaction[^\"]*)\"").Groups[1].Value;
        using var saved = await browser.SubmitAsync(await browser.PageAsync(link), "log-reaction", ("severity", "2"), ("description", "Hives"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("Egg", Assert.Single(Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions).Foods).Name);
    }

    [Fact]
    public async Task Whats_in_a_meal_says_which_is_an_allergen_and_a_plan_from_before_a_reaction_isnt_offered_first()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (oats, milk, pear) = (await api.FoodAsync("Oats"), await api.FoodAsync("Milk", allergen: true), await api.FoodAsync("Pear"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id }, new MealFood { FoodId = milk.Id } } });
        var id = (await ServeAsync(api, 1, [], porridge.Id))[0].Id;
        Assert.Contains("Porridge had Oats and Milk (allergen).", Browsing.Words(await browser.PageAsync("/feeding/solids/sitting/" + id)));
        var today = LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{today:yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner, Items = { new PlannedItem { FoodId = milk.Id }, new PlannedItem { MealId = porridge.Id }, new PlannedItem { FoodId = pear.Id } } });
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { milk.Id } });
        var page = await browser.PageAsync("/feeding/log/solids");
        var first = Regex.Match(page, "(?s)Planned for today</p>(.*?)<p class=\"sub\"").Groups[1].Value;
        Assert.Contains("Pear", first);
        Assert.DoesNotContain("Milk", first);
        Assert.DoesNotContain("Porridge", first);
        Assert.Contains("Milk", page);
    }
}
