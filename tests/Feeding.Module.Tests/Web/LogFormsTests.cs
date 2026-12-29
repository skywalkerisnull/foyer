using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>What today's app's log sheets can do, as a browser without JavaScript does it, and the pieces the scripts ask for.</summary>
public class LogFormsTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static async Task<List<Serving>> ServeAsync(HttpClient api, double hoursAgo, params int[] foods) =>
        [.. (await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hoursAgo), TimeZone = Sydney, MealOfDay = MealOfDay.Lunch, FoodIds = { foods } })).Servings];
    private static async Task<IEnumerable<string>> EatenAsync(HttpClient api, string id) => (await api.GetAsync<Sitting>($"sittings/{id}")).Servings.Select(s => s.Name).Order();
    private static async Task<List<Measurement>> MeasuredAsync(HttpClient api) => [.. (await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements];
    private static string To(HttpResponseMessage answer) => new Uri(new Uri("http://localhost"), answer.Headers.Location!).PathAndQuery;
    private static string Plain(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task Several_new_foods_are_made_at_once_each_an_allergen_or_not()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        // A comma in a name doesn't make it two.
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/solids"), "log-solids", ("new_food", "Kiwi, green"), ("new_food_2", "Cashew"), ("new_allergen_2", "true"), ("new_food_4", "Plum"), ("new_allergen_3", "true"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal([("Cashew", true), ("Kiwi, green", false), ("Plum", false)], (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Select(f => (f.Name, f.Allergen)).Order());
        // The same when it's a whole sitting that's changed.
        var id = (await ServeAsync(api, 3, (await api.FoodAsync("Pear")).Id))[0].Id;
        using var changed = await browser.SubmitAsync(await browser.PageAsync("/feeding/solids/sitting/" + id), "sitting", ("new_food", "Leek"), ("new_food_2", "Corn"));
        Assert.Equal(["Corn", "Leek", "Pear"], await EatenAsync(api, id));
    }

    [Fact]
    public async Task The_meal_is_saved_first_and_then_the_reaction_form_has_its_foods_day_and_time()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, oats) = (await api.FoodAsync("Pear"), await api.FoodAsync("Oats"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id } } });
        var page = await browser.PageAsync("/feeding/log/solids");
        // Enter presses a form's first button, which only saves.
        Assert.Matches("(?s)<button class=\"btn p saves\"[^>]*>Save solids</button>.*name=\"then\" value=\"reaction\"", page);
        var day = Today.AddDays(-1);
        (string, string?)[] typed = [("food_ids", $"{pear.Id}"), ("meal_ids", $"{porridge.Id}"), ("new_food", "Kiwi"), ("date", $"{day:yyyy-MM-dd}"), ("time", "12:05"), ("then", "reaction")];
        // Nothing chosen: nothing is saved, and it stays on this form.
        using var none = await browser.SubmitAsync(page, "log-solids", ("then", "reaction"));
        Assert.Contains("Choose what was eaten", await none.Content.ReadAsStringAsync(Ct));

        using var saved = await browser.SubmitAsync(page, "log-solids", typed);
        var to = To(saved);
        Assert.StartsWith("/feeding/log/reaction?", to, StringComparison.Ordinal);
        var kiwi = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Kiwi");
        var form = await browser.PageAsync(to);
        Assert.Contains("The meal is recorded", form);
        var (_, fields) = Browsing.Form(form, "log-reaction");
        Assert.Equal(new[] { pear.Id, oats.Id, kiwi.Id }.Order(), fields["food_ids"].Split(',').Select(int.Parse).Order());
        Assert.Equal(($"{day:yyyy-MM-dd}", "12:05"), (fields["date"], fields["time"]));
        Assert.False(fields.ContainsKey("severity"));

        // In the sheet the one form takes the other's place. Pressed twice, it's one meal.
        var (_, again) = Browsing.Form(page, "log-solids", typed);
        using var piece = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/solids/panel", "/feeding/today", again);
        var inSheet = await piece.Content.ReadAsStringAsync(Ct);
        Assert.Contains("The meal is recorded", inSheet);
        Assert.Contains("feeding:changed", piece.Headers.GetValues("HX-Trigger").Single());
        Assert.Equal(fields["food_ids"], Browsing.Form(inSheet, "log-reaction").Fields["food_ids"]);
        Assert.Equal(3, (await api.GetAsync<ListServingsResponse>($"servings?first={day:yyyy-MM-dd}&last={day:yyyy-MM-dd}")).Servings.Count);
    }

    [Theory, InlineData("weight_kg", "5.2"), InlineData("length_cm", "61")]
    public async Task A_head_with_only_one_other_is_two_records_at_one_time(string with, string figure)
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var page = await browser.PageAsync("/feeding/log/measurement");
        // A slip in either, and neither is saved.
        using var wrong = await browser.SubmitAsync(page, "log-measurement", (with, figure), ("head_cm", "380"));
        Assert.Matches("id=\"head_cm-error\"[^>]*>Use 15 to 65 cm", await wrong.Content.ReadAsStringAsync(Ct));
        Assert.Empty(await MeasuredAsync(api));
        // Sent twice, it's still these two.
        foreach (var __ in Enumerable.Range(0, 2))
        {
            using var saved = await browser.SubmitAsync(page, "log-measurement", (with, figure), ("head_cm", "38"), ("notes", "At the clinic"));
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        }

        var made = await MeasuredAsync(api);
        Assert.Equal(2, made.Count);
        Assert.Equal(made[0].Time, made[1].Time);
        Assert.Equal(38, Assert.Single(made, m => m.HasHeadCm).HeadCm);
        Assert.Single(made, m => m.Notes == "At the clinic");
        Assert.All(made, m => Assert.Equal(1, (m.HasWeightKg ? 1 : 0) + (m.HasLengthCm ? 1 : 0) + (m.HasHeadCm ? 1 : 0)));
    }

    /// <summary>The second is refused by the database after the first is saved: the form says which is which, and holds only what's left.</summary>
    [Fact]
    public async Task If_only_one_of_the_two_is_saved_it_says_so_and_the_other_can_be_sent_again()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        async Task SqlAsync(string sql)
        {
            await using var db = new Npgsql.NpgsqlConnection(app.Tables);
            await db.OpenAsync(Ct);
            await using var run = new Npgsql.NpgsqlCommand(sql, db);
            await run.ExecuteNonQueryAsync(Ct);
        }

        await SqlAsync("""ALTER TABLE "Measurements" ADD CONSTRAINT no_heads CHECK ("MeasurementType" <> 'HeadCircumference')""");
        using var half = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/measurement"), "log-measurement", ("weight_kg", "5.2"), ("clothing_grams", "100"), ("head_cm", "38"));
        var html = await half.Content.ReadAsStringAsync(Ct);
        Assert.Contains("5.1 kg is recorded. The head isn't yet", Browsing.Words(html));
        var (_, left) = Browsing.Form(html, "log-measurement");
        Assert.Equal(("", "38"), (left["weight_kg"], left["head_cm"]));
        await SqlAsync("""ALTER TABLE "Measurements" DROP CONSTRAINT no_heads""");
        // Typed again, the weight would be there twice.
        using (var twice = await browser.SubmitAsync(html, "log-measurement", ("weight_kg", "5.2")))
        {
            html = await twice.Content.ReadAsStringAsync(Ct);
            Assert.Contains("That's recorded already", Browsing.Words(html));
            Assert.Single(await MeasuredAsync(api));
        }

        using var rest = await browser.SubmitAsync(html, "log-measurement", ("weight_kg", ""));
        Assert.Equal(HttpStatusCode.Redirect, rest.StatusCode);
        Assert.Equal(["head 38 cm", "weight 5.1"], (await MeasuredAsync(api)).Select(m => m.HasHeadCm ? $"head {m.HeadCm} cm" : $"weight {m.WeightKg}").Order());
    }

    [Fact]
    public async Task Any_one_of_several_foods_opens_the_whole_meal_and_ones_own_page_is_a_press_further()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (pear, ham) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var made = await ServeAsync(api, 1, pear.Id, ham.Id);
        var one = made.Single(s => s.Name == "Ham").Id[5..];
        using var opened = await browser.GetAsync($"/feeding/timeline/solids/{one}?view=list&kind=4", Ct);
        Assert.Equal(HttpStatusCode.Redirect, opened.StatusCode);
        var whole = To(opened);
        Assert.StartsWith($"/feeding/solids/sitting/food-{one}?", whole, StringComparison.Ordinal);
        var page = await browser.PageAsync(whole);
        // Back to where it was opened from, as it was.
        Assert.Matches("href=\"/feeding/timeline\\?[^\"]*view=list&amp;kind=4\"[^>]*>Cancel", page);
        var alone = Regex.Match(Plain(page), $"href=\"(/feeding/timeline/solids/{one}\\?[^\"]*alone=true)\"").Groups[1].Value;
        var own = await browser.PageAsync(alone);
        Assert.Contains("This page changes only Ham", Browsing.Words(own));
        using var noted = await browser.SubmitAsync(own, "log-solids", ("notes", "Spat out"));
        Assert.StartsWith("/feeding/timeline?", To(noted), StringComparison.Ordinal);
        Assert.Equal(["", "Spat out"], (await api.GetAsync<Sitting>($"sittings/food-{one}")).Servings.Select(s => s.Notes).Order());

        // All of it deleted from there is said there, and put back.
        using var gone = await browser.SubmitAsync(await browser.PageAsync(whole), "delete");
        var list = await browser.PageAsync(To(gone));
        Assert.Contains("Solids deleted", Browsing.Words(list));
        using var back = await browser.SubmitAsync(list, "undo");
        Assert.Equal(["Ham", "Pear"], await EatenAsync(api, $"food-{one}"));
        // One by itself is its own page, as before.
        var alones = (await ServeAsync(api, 5, pear.Id))[0].Id[5..];
        Assert.Contains("log-solids", await browser.PageAsync($"/feeding/timeline/solids/{alones}"));
    }

    [Fact]
    public async Task An_entry_opens_and_is_saved_in_the_sheet()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90 });
        var at = $"/feeding/timeline/feed/{feed.Id}/panel?view=list";
        async Task<string> OpenedAsync(string path)
        {
            using var piece = await browser.PieceAsync(HttpMethod.Get, path, "/feeding/timeline?view=list");
            Assert.Equal(HttpStatusCode.OK, piece.StatusCode);
            return await piece.Content.ReadAsStringAsync(Ct);
        }

        var form = await OpenedAsync(at);
        Assert.DoesNotContain("</html>", form);
        Assert.Contains("Change a feed", form);
        Assert.Contains($"hx-post=\"/feeding/timeline/feed/{feed.Id}/panel?", form);
        using var wrong = await browser.PieceAsync(HttpMethod.Post, at, "/feeding/timeline", Browsing.Form(form, "log-feed", ("formula_ml", "lots")).Fields);
        Assert.Contains("Enter a whole number", await wrong.Content.ReadAsStringAsync(Ct));
        using var saved = await browser.PieceAsync(HttpMethod.Post, at, "/feeding/timeline", Browsing.Form(form, "log-feed", ("formula_ml", "95")).Fields);
        Assert.Contains("feeding:logged", saved.Headers.GetValues("HX-Trigger").Single());
        // Someone else's change meanwhile is shown in it.
        using var clash = await browser.PieceAsync(HttpMethod.Post, at, "/feeding/timeline", Browsing.Form(form, "log-feed", ("formula_ml", "100")).Fields);
        Assert.Contains("This changed while you had it open", await clash.Content.ReadAsStringAsync(Ct));
        Assert.Equal(95, (await api.GetAsync<Feed>($"feeds/{feed.Id}")).FormulaMl);

        // Several eaten together open as one, and what's taken off can be put back.
        var (pear, ham) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var made = await ServeAsync(api, 1, pear.Id, ham.Id);
        var whole = await OpenedAsync($"/feeding/timeline/solids/{made[0].Id[5..]}/panel?back=today");
        Assert.Contains("Change what was eaten", whole);
        using var less = await browser.PieceAsync(HttpMethod.Post, $"/feeding/solids/sitting/{made[0].Id}/panel?back=today", "/feeding/today", Browsing.Form(whole, "sitting", ("food_ids", $"{pear.Id}")).Fields);
        var to = less.Headers.GetValues("HX-Redirect").Single();
        Assert.StartsWith("/feeding/today?", to, StringComparison.Ordinal);
        using var back = await browser.SubmitAsync(await browser.PageAsync(to), "undo");
        Assert.Equal(["Ham", "Pear"], await EatenAsync(api, made.Single(s => s.Name == "Pear").Id));

        await AccessTests.LeaveAsync(app, browser);
        using var refused = await browser.PieceAsync(HttpMethod.Get, at, "/feeding/timeline");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task The_forms_say_what_todays_apps_do()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        Assert.Contains("href=\"/feeding/medicines/new\"", await browser.PageAsync("/feeding/log/dose"));
        Assert.Matches("When.*Suspected foods.*Severity.*Mild.*Moderate.*Severe.*What did you see\\?.*Notes for the clinician", Browsing.Words(await browser.PageAsync("/feeding/log/reaction")));
        Assert.DoesNotMatch("name=\"severity\"[^>]*checked", await browser.PageAsync("/feeding/log/reaction"));
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(1.5) });
        Assert.Matches("Asleep since .*Awake now, save 1h 30m", Browsing.Words(await browser.PageAsync("/feeding/log/sleep")));
        await AccessTests.LeaveAsync(app, browser, "feeding.log");
        Assert.DoesNotContain("/feeding/medicines/new", await browser.PageAsync("/feeding/log/dose"));
    }

    [Fact]
    public async Task The_week_says_how_often_and_marks_allergens_and_the_plan_counts_its_meals()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, pear, milk) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Pear"), await api.FoodAsync("Milk", allergen: true));
        foreach (var hours in (int[])[24, 48]) await ServeAsync(api, hours, egg.Id);
        await ServeAsync(api, 24, milk.Id);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { milk.Id } });
        var page = await browser.PageAsync("/feeding/solids");
        string Row(int food) => Regex.Match(page, $"<tr data-food=\"{food}\".*?</tr>", RegexOptions.Singleline).Value;
        Assert.Matches("Egg.*Allergen.*×2 · every \\d+ d", Browsing.Words(Row(egg.Id)));
        Assert.DoesNotContain("Allergen", Row(pear.Id));
        Assert.Contains("—", Browsing.Words(Row(pear.Id)));
        // How often to give it isn't said of what's been reacted to.
        Assert.DoesNotContain("every", Browsing.Words(Row(milk.Id)));
        Assert.Contains($"{Today.ToString("MMM", System.Globalization.CultureInfo.GetCultureInfo("en-AU"))}</small>", page);
        Assert.Matches($"data-day=\"{Today:yyyy-MM-dd}\"[^>]* data-today", Row(egg.Id));

        Assert.Contains("Nothing planned yet", Browsing.Words(await browser.PageAsync("/feeding/solids/plan")));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{Today:yyyy-MM-dd}", MealOfDay = MealOfDay.Lunch, Items = { new PlannedItem { FoodId = egg.Id }, new PlannedItem { FoodId = pear.Id } } });
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{Today.AddDays(13):yyyy-MM-dd}", MealOfDay = MealOfDay.Snack, Items = { new PlannedItem { FoodId = pear.Id } } });
        Assert.Contains("2 of 56 meals planned", Browsing.Words(await browser.PageAsync("/feeding/solids/plan")));
    }

    [Fact]
    public async Task Vitamin_d_says_when_its_been_given_today_and_boxes_say_what_to_write()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        Assert.Contains("Not given yet today", Browsing.Words(await browser.PageAsync("/feeding/log/feed")));
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, VitaminD = true });
        Assert.Contains("Already given today", Browsing.Words(await browser.PageAsync("/feeding/log/feed")));
        foreach (var kind in (string[])["feed", "nappy", "measurement", "solids", "event", "reaction"]) Assert.Matches("<textarea[^>]*name=\"notes\"[^>]* placeholder=\"[^\"]{6,}\"", await browser.PageAsync($"/feeding/log/{kind}"));
        // Short to look at, and in full to hear.
        Assert.Matches("(?s)Wet</legend>.*None.*aria-hidden=\"true\">S<.*Small.*>M<.*Medium.*>L<.*Large", await browser.PageAsync("/feeding/log/nappy"));
        var solids = await browser.PageAsync("/feeding/log/solids");
        Assert.True(solids.IndexOf(">Meal</legend>", StringComparison.Ordinal) is > 0 and var meal && meal < solids.IndexOf("What was eaten</legend>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_food_can_be_logged_from_the_grid_but_what_was_reacted_to_or_is_made_from_or_named_after_it()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (peanut, pear) = (await api.FoodAsync("Peanut", allergen: true), await api.FoodAsync("Pear"));
        var (sauce, named, purée) = (await api.FoodAsync("Satay", from: peanut.Id), await api.FoodAsync("Peanut butter"), await api.FoodAsync("Pear purée", from: pear.Id));
        string Row(string page, int food) => Regex.Match(page, $"<tr data-food=\"{food}\".*?</tr>", RegexOptions.Singleline).Value;
        var before = await browser.PageAsync("/feeding/solids");
        foreach (var food in new[] { peanut, pear, sauce, named, purée }) Assert.Contains($"/feeding/log/solids?food={food.Id}&", Plain(Row(before, food.Id)));
        Assert.Matches("id=\"other-foods\"[^>]* open", before);
        await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { peanut.Id } });
        var after = await browser.PageAsync("/feeding/solids");
        foreach (var food in new[] { peanut, sauce, named }) Assert.DoesNotContain("/feeding/log/solids", Row(after, food.Id));
        foreach (var food in new[] { pear, purée }) Assert.Contains("/feeding/log/solids", Row(after, food.Id));
    }

    [Fact]
    public async Task The_plan_has_snack_before_dinner()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        Assert.Matches("Today.*Breakfast.*Lunch.*Snack.*Dinner.*Tomorrow", Browsing.Words(await browser.PageAsync("/feeding/solids/plan")));
    }

    /// <summary>In January, December is only last week, and in December January is only next.</summary>
    [Theory, InlineData("2026-12-28", "2027-01-01", "Fri 1 Jan"), InlineData("2027-01-04", "2026-12-26", "Sat 26 Dec"), InlineData("2027-01-04", "2026-01-26", "26/01/2026"), InlineData("2026-12-28", "2026-01-26", "Mon 26 Jan")]
    public void A_day_near_the_new_year_has_its_weekday(string today, string day, string said) =>
        Assert.Equal(said, Feeding.Module.Web.Household.Day(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));
}
