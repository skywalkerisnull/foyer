using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>"Also for" on what was eaten and what's planned.</summary>
public class AlsoForPagesTests(Containers containers)
{
    private const string Yes = "also_if_reacted", Plan = "/feeding/solids/plan/2031-05-04/lunch";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Fields(string html) => Regex.Match(html, "<fieldset[^>]*id=\"also-for\".*?</fieldset>", RegexOptions.Singleline).Value;

    private static async Task<int> EatenAsync(HttpClient api, int baby) =>
        (await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id={baby}")).Servings.Count;
    private static async Task<int> PlannedAsync(HttpClient api, int baby) =>
        (await api.GetAsync<ListPlannedMealsResponse>($"plans?first=2031-05-04&last=2031-05-04&baby_id={baby}")).PlannedMeals.Sum(m => m.Items.Count);

    [Fact]
    public async Task With_one_child_nothing_shows_and_with_several_none_is_ticked()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        foreach (var path in (string[])["/feeding/log/solids", Plan]) Assert.DoesNotContain("also", await browser.PageAsync(path), StringComparison.OrdinalIgnoreCase);
        // One kept from then says nothing of it, and is taken for the one it was for.
        var before = await browser.PageAsync("/feeding/log/solids");

        var home = await AlsoForTests.HomeAsync(api);
        using (var late = await LaterAsync(browser, before, ("food_ids", $"{home.Pear}"))) Assert.DoesNotContain("error=", late.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal((1, 0, 0), (await EatenAsync(api, 1), await EatenAsync(api, home.Jay), await EatenAsync(api, home.Robin)));

        await ChildrenTests.PutAwayAsync(api, home.Robin);
        foreach (var path in (string[])["/feeding/log/solids", Plan])
        {
            foreach (var (baby, other, name) in new[] { (1, home.Jay, "Jay"), (home.Jay, 1, "Wren") })
            {
                var fields = Fields(await browser.PageAsync($"{path}?baby={baby}"));
                Assert.Equal([$"{other}"], Regex.Matches(fields, "name=\"also_for_ids\" value=\"(\\d+)\"").Select(m => m.Groups[1].Value));
                Assert.Contains(name, Browsing.Words(fields), StringComparison.Ordinal);
                Assert.DoesNotContain(" checked", fields, StringComparison.Ordinal);
            }
        }

        // What's eaten already is one child's.
        var made = (await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id=1")).Servings[0].Id;
        Assert.Empty(Fields(await browser.PageAsync($"/feeding/timeline/solids/{made.Split('-')[1]}?baby=1")));
    }

    private static Task<HttpResponseMessage> LaterAsync(HttpClient browser, string page, params (string, string?)[] typed)
    {
        var (action, fields) = Browsing.Form(page, "log-solids", typed);
        return browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Rest.NewId() } } }, Ct);
    }

    [Fact]
    public async Task Logged_for_two_its_said_for_both_and_sent_twice_is_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/log/solids?baby=1");
        for (var twice = 0; twice < 2; twice++)
        {
            var (_, fields) = Browsing.Form(page, "log-solids", ("food_ids", $"{home.Pear}"), ("also_for_ids", $"{home.Jay}"));
            using var panel = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/solids/panel", "/feeding/today", fields);
            Assert.Contains("Pear recorded for Wren and Jay, ", Assert.Single(panel.Headers.GetValues("HX-Trigger")), StringComparison.Ordinal);
        }

        Assert.Equal((1, 1, 0), (await EatenAsync(api, 1), await EatenAsync(api, home.Jay), await EatenAsync(api, home.Robin)));
        // For one, it's said as it was.
        var (_, alone) = Browsing.Form(await browser.PageAsync("/feeding/log/solids?baby=1"), "log-solids", ("food_ids", $"{home.Pear}"));
        using var one = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/solids/panel", "/feeding/today", alone);
        Assert.Contains("Pear recorded, ", Assert.Single(one.Headers.GetValues("HX-Trigger")), StringComparison.Ordinal);

        // Deleting one child's, and undoing that, is that child's alone.
        var jays = (await api.GetAsync<ListServingsResponse>($"servings?first={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}&last={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}&baby_id={home.Jay}")).Servings[0].Id.Split('-')[1];
        using var gone = await browser.SubmitAsync(await browser.PageAsync($"/feeding/timeline/solids/{jays}?baby={home.Jay}"), "delete");
        Assert.Equal((2, 0), (await EatenAsync(api, 1), await EatenAsync(api, home.Jay)));
        var after = await browser.PageAsync(gone.Headers.Location!.ToString());
        using var undone = await browser.SubmitAsync(after, "undo");
        Assert.Equal((2, 1), (await EatenAsync(api, 1), await EatenAsync(api, home.Jay)));
    }

    [Fact]
    public async Task A_child_who_has_reacted_is_named_and_needs_a_yes_of_their_own()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        await AlsoForTests.ReactedAsync(api, 1, home.Egg);
        var browser = await app.SignInAsync("sam");
        foreach (var (path, form, count) in new (string, string, Func<int, Task<int>>)[] { ("/feeding/log/solids", "log-solids", b => EatenAsync(api, b)), (Plan, "plan", b => PlannedAsync(api, b)) })
        {
            using var first = await browser.SubmitAsync(await browser.PageAsync(path + "?baby=1"), form, ("food_ids", $"{home.Egg}"), ("also_for_ids", $"{home.Jay},{home.Robin}"));
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var asked = await first.Content.ReadAsStringAsync(Ct);
            var fields = Fields(asked);
            Assert.Contains("Jay: A reaction to Egg is recorded. Ask your doctor before giving it again.", Browsing.Words(fields), StringComparison.Ordinal);
            Assert.Contains("Save it for Jay anyway", Browsing.Words(fields), StringComparison.Ordinal);
            // Who was ticked still is, and the yes isn't.
            Assert.Equal(2, Regex.Matches(fields, "name=\"also_for_ids\"[^>]* checked").Count);
            Assert.DoesNotMatch($"name=\"{Yes}\"[^>]* checked", fields);
            Assert.Equal((0, 0, 0), (await count(1), await count(home.Jay), await count(home.Robin)));

            // Wren's own question is asked of a plan, and answering it is no answer about Jay.
            (string, string?)[] sure = form == "plan" ? [("even_if_reacted_ids", $"{home.Egg}")] : [];
            using var second = await browser.SubmitAsync(asked, form, sure);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            Assert.Equal((0, 0, 0), (await count(1), await count(home.Jay), await count(home.Robin)));
            using var saved = await browser.SubmitAsync(await second.Content.ReadAsStringAsync(Ct), form, [.. sure, (Yes, $"{home.Jay}-{home.Egg}")]);
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            Assert.Equal((1, 1, 1), (await count(1), await count(home.Jay), await count(home.Robin)));
            if (form == "plan") Assert.Contains("Saved for Wren, Jay and Robin", Browsing.Words(await browser.PageAsync(saved.Headers.Location!.ToString())), StringComparison.Ordinal);
        }
    }

    /// <summary>A meal and a food are every child's, so their forms ask about each, and a yes read before somebody else's change or another's reaction is none.</summary>
    [Fact]
    public async Task A_shared_meal_or_food_needs_a_yes_for_each_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        var browser = await app.SignInAsync("sam");
        static string Box(string html) => Regex.Match(html, $"<input[^>]*name=\"{Yes}\"[^>]*>").Value;

        var page = await browser.PageAsync("/feeding/meals/new?baby=1");
        Assert.Equal("", Box(page));
        using var first = await browser.SubmitAsync(page, "recipe", ("name", "Brunch"), ("food_ids", $"{home.Egg}"));
        var asked = await first.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Jay: A reaction to Egg is recorded", Browsing.Words(asked), StringComparison.Ordinal);
        Assert.Contains($"value=\"{home.Jay}-{home.Egg}\"", Box(asked), StringComparison.Ordinal);
        Assert.DoesNotContain(" checked", Box(asked), StringComparison.Ordinal);
        // Wren has reacted to it since it was read.
        await AlsoForTests.ReactedAsync(api, 1, home.Egg);
        using var second = await browser.SubmitAsync(asked, "recipe", (Yes, $"{home.Jay}-{home.Egg}"));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        asked = await second.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Wren: A reaction to Egg is recorded", Browsing.Words(asked), StringComparison.Ordinal);
        Assert.DoesNotContain(" checked", Box(asked), StringComparison.Ordinal);
        using var third = await browser.SubmitAsync(asked, "recipe", (Yes, $"1-{home.Egg},{home.Jay}-{home.Egg}"));
        Assert.Equal(HttpStatusCode.Redirect, third.StatusCode);

        using var named = await browser.SubmitAsync(await browser.PageAsync("/feeding/foods/new?baby=1"), "food", ("name", "Boiled egg"));
        asked = await named.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"value=\"1-{home.Egg},{home.Jay}-{home.Egg}\"", Box(asked), StringComparison.Ordinal);
        using var sure = await browser.SubmitAsync(asked, "food", (Yes, $"1-{home.Egg},{home.Jay}-{home.Egg}"));
        Assert.Equal(HttpStatusCode.Redirect, sure.StatusCode);

        // Someone else changes the meal meanwhile: a yes was to it as it was.
        var meal = await api.PostAsync<Meal>("meals?baby_id=1", new Meal { Name = "Lunch box", Foods = { new MealFood { FoodId = home.Pear } } });
        page = await browser.PageAsync($"/feeding/meals/{meal.Id}?baby=1");
        meal.Notes = "Cold";
        await api.PutAsync<Meal>($"meals/{meal.Id}?baby_id=1", meal);
        using var crossed = await browser.SubmitAsync(page, "recipe", ("food_ids", $"{home.Egg},{home.Pear}"), (Yes, $"1-{home.Egg},{home.Jay}-{home.Egg}"));
        Assert.Equal(HttpStatusCode.OK, crossed.StatusCode);
        using var again = await browser.SubmitAsync(await crossed.Content.ReadAsStringAsync(Ct), "recipe");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains($"value=\"1-{home.Egg},{home.Jay}-{home.Egg}\"", Box(await again.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        Assert.Single((await api.GetAsync<Meal>($"meals/{meal.Id}?baby_id=1")).Foods);

        // Save pressed twice with the yes: the first did it, and the second isn't someone else's change.
        page = await browser.PageAsync($"/feeding/meals/{meal.Id}?baby=1");
        for (var n = 0; n < 2; n++)
        {
            using var pressed = await browser.SubmitAsync(page, "recipe", ("food_ids", $"{home.Egg},{home.Pear}"), (Yes, $"1-{home.Egg},{home.Jay}-{home.Egg}"));
            Assert.Equal(HttpStatusCode.Redirect, pressed.StatusCode);
        }
    }

    /// <summary>A phone's queue takes a page for a success, so what's wrong is in the address, in words, and nobody's is recorded.</summary>
    [Fact]
    public async Task Refused_later_it_says_so_in_its_address()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var home = await AlsoForTests.HomeAsync(api);
        var browser = await app.SignInAsync("sam");
        var page = await browser.PageAsync("/feeding/log/solids?baby=1");
        await AlsoForTests.ReactedAsync(api, home.Jay, home.Egg);
        var why = await WhyAsync(home.Jay);
        Assert.Contains("Jay: A reaction to Egg is recorded", why, StringComparison.Ordinal);
        Assert.Contains("Nothing was recorded for anyone", why, StringComparison.Ordinal);
        Assert.DoesNotContain($"{home.Jay}-{home.Egg}", why, StringComparison.Ordinal);
        await ChildrenTests.PutAwayAsync(api, home.Robin);
        Assert.Contains("put away", await WhyAsync(home.Robin), StringComparison.Ordinal);
        Assert.Equal((0, 0, 0), (await EatenAsync(api, 1), await EatenAsync(api, home.Jay), await EatenAsync(api, home.Robin)));

        async Task<string> WhyAsync(int other)
        {
            using var refused = await LaterAsync(browser, page, ("food_ids", $"{home.Egg}"), ("also_for_ids", $"{other}"));
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
            return System.Web.HttpUtility.ParseQueryString(new Uri(app.Address, refused.Headers.Location!).Query)["error"] ?? "";
        }
    }
}
