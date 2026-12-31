using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>What is round each of Feeding's pages, as today's app has it: six buttons for logging, the last feed, whose it is, and the charts.</summary>
public class RoundPagesTests(Containers containers)
{
    private static string Above(string page) => Regex.Match(page, "(?s)<div class=\"above\">.*?<div id=\"sync-bar\"").Value;
    private static string Beside(string page) => Regex.Match(page, "(?s)<aside class=\"beside\".*?</aside>").Value;
    private static List<string> Kinds(string html) => [.. Regex.Matches(html, "href=\"/feeding/log/([a-z]+)\"").Select(m => m.Groups[1].Value)];

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_six_and_the_last_feed_are_on_every_page(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        Assert.Contains("No feeds yet", Browsing.Words(Above(await browser.PageAsync("/feeding/more"))));
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(2) });
        await api.PutAsync<Baby>("baby", new Baby { Name = "Robin", BirthDate = $"{DateTime.UtcNow.AddDays(-100):yyyy-MM-dd}" });
        foreach (var path in (string[])["today", "timeline", "charts", "charts/sleep", "more", "solids", "foods", "medicines", "formula", "events", "files", "log"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            Assert.Equal(["feed", "nappy", "sleep", "solids", "dose", "measurement", "event", "reaction"], Kinds(Above(page)));
            Assert.Matches("Last feed.*2h", Browsing.Words(Above(page)));
            Assert.Matches(@"Robin.*3 months, \d+ days old", Browsing.Words(Beside(page)));
            // The charts are listed while one of them, or the page of them, is open.
            Assert.Equal(path.StartsWith("charts", StringComparison.Ordinal) ? 10 : 0, Regex.Count(Beside(page), "href=\"/feeding/charts/[a-z]+\""));
        }

        Assert.Matches("href=\"/feeding/charts/sleep\"[^>]*aria-current=\"page\"", Beside(await browser.PageAsync("/feeding/charts/sleep")));
        Assert.Empty(Above(await browser.PageAsync("/")));

        // Someone who may not log is told, and offered nothing.
        await AccessTests.LeaveAsync(app, browser, "feeding.food");
        var looking = Above(await browser.PageAsync("/feeding/more"));
        Assert.Empty(Kinds(looking));
        Assert.Contains("Last feed", Browsing.Words(looking));
    }

    /// <summary>The buttons are what it's for: they don't wait for the last feed, which comes once it can (live.js).</summary>
    [Fact]
    public async Task A_last_feed_that_takes_long_doesnt_take_the_buttons_with_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(24 * 100) });
        await browser.PageAsync("/feeding/formula");
        await using (var db = new Npgsql.NpgsqlConnection(app.Tables))
        {
            await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var held = await db.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using var hold = new Npgsql.NpgsqlCommand("LOCK TABLE \"FeedingEntries\" IN ACCESS EXCLUSIVE MODE", db, held);
            await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            var above = Above(await browser.PageAsync("/feeding/formula"));
            Assert.Equal(8, Kinds(above).Count);
            Assert.DoesNotContain("No feeds yet", Browsing.Words(above));
            Assert.Contains("id=\"live-round\"", above);
        }

        // However long ago it was.
        Assert.Matches("Last feed.*ago", Browsing.Words(await browser.PageAsync("/feeding/last-feed")));
    }

    /// <summary>An app opened from a phone's own screen may have no other way back.</summary>
    [Fact]
    public async Task There_is_a_way_back_at_the_top()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        var pear = await api.FoodAsync("Pear");
        foreach (var (at, back, called) in (ValueTuple<string, string, string>[])[("solids", "more", "More"), ("foods", "more", "More"), ("reactions", "more", "More"), ("medicines", "more", "More"), ("vitamin-d", "more", "More"),
            ("formula", "more", "More"), ("sleep", "more", "More"), ("observations", "more", "More"), ("events", "more", "More"), ("baby", "more", "More"), ("files", "more", "More"), ("charts", "more", "More"),
            ("charts/sleep", "charts", "Charts"), ($"foods/{pear.Id}", "foods", "Foods and meals"), ("foods/new", "foods", "Foods and meals"), ("meals/new", "foods", "Foods and meals"), ("medicines/new", "medicines", "Medicines"), ("solids/plan", "solids", "Solids")])
        {
            Assert.True(Regex.IsMatch(await browser.PageAsync("/feeding/" + at), $"(?s)<div class=\"head[^\"]*\">\\s*<a class=\"ib up\" href=\"/feeding/{back}\" aria-label=\"Back to {called}\""), at);
        }

        foreach (var at in (string[])["today", "timeline", "more"]) Assert.DoesNotContain("class=\"ib up\"", await browser.PageAsync("/feeding/" + at));
    }

    [Fact]
    public async Task Today_counts_whats_overdue_and_says_when_no_allergen_is_tracked()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        Assert.Contains("No allergens tracked", Browsing.Words(await browser.PageAsync("/feeding/today")));
        foreach (var name in (string[])["Egg", "Milk"])
        {
            var food = await api.PostAsync<Food>("foods", new Food { Name = name, Tier = FoodTier.Food, Allergen = true, EveryDays = 3 });
            await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { food.Id }, TimeZone = "Australia/Sydney", Time = Rest.Ago(24 * 10) });
        }

        var today = await browser.PageAsync("/feeding/today");
        Assert.DoesNotContain("No allergens tracked", Browsing.Words(today));
        Assert.Matches("2 .*Egg and Milk", Browsing.Words(Regex.Match(today, "(?s)<a class=\"late-foods\" href=\"/feeding/solids\".*?</a>").Value));
        // From a square of the tracker, why it's asked for is beside the food.
        var egg = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Egg");
        Assert.Contains("Egg is an allergen, to be given every 3 days", Browsing.Words(await browser.PageAsync($"/feeding/log/solids?food={egg.Id}")));
        // One for one food on one day is short: which meal, and notes. The rest is folded, and stays so when it's sent and refused.
        var short_ = await browser.PageAsync($"/feeding/log/solids?food={egg.Id}&date={Rest.At(DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-ddT12:00Z")).ToDateTime():yyyy-MM-dd}");
        Assert.Matches("(?s)<details class=\"more\"><summary>At <span data-at[^>]*>\\d\\d:\\d\\d</span>. Add more, or change the time</summary>.*What was eaten.*name=\"new_food\".*name=\"time\".*</details>.*name=\"notes\"", short_);
        Assert.Contains("Log Egg", Browsing.Words(short_));
        using (var refused = await browser.SubmitAsync(short_, "log-solids", ("time", "")))
        {
            var again = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("<details class=\"more\" open", again); // What's wrong is in it.
            Assert.Contains("Log Egg", Browsing.Words(again));
        }

        Assert.DoesNotContain("<summary>Add more", await browser.PageAsync("/feeding/log/solids"));
        Assert.DoesNotContain("<summary>Add more", await browser.PageAsync($"/feeding/log/solids?food={egg.Id}"));
        await api.PostAsync<Reaction>("reactions?time_zone=Australia/Sydney", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        Assert.DoesNotContain("to be given every", Browsing.Words(await browser.PageAsync($"/feeding/log/solids?food={egg.Id}")));
    }

    [Fact]
    public async Task An_ingredient_has_a_button_and_reactions_lead_with_the_food()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var (browser, api) = (await app.SignInAsync("sam"), await app.ApiAsync());
        Assert.Contains("href=\"/feeding/foods/new?tier=2\"", await browser.PageAsync("/feeding/foods"));
        Assert.Equal("2", Browsing.Form(await browser.PageAsync("/feeding/foods/new?tier=2"), "food").Fields["tier"]);
        Assert.Equal("1", Browsing.Form(await browser.PageAsync("/feeding/foods/new?tier=9"), "food").Fields["tier"]);
        var egg = await api.FoodAsync("Egg");
        await api.PostAsync<Reaction>("reactions?time_zone=Australia/Sydney", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        var page = Browsing.Words(await browser.PageAsync("/feeding/reactions"));
        Assert.Matches("Record a reaction.*Egg Mild Hives.*Phone 000", page);
        Assert.DoesNotContain("Could it be anaphylaxis?", page);
        // Who may only look has no form to be told on, and mustn't have to go past every one of them.
        await AccessTests.LeaveAsync(app, browser, "feeding.food");
        var look = await browser.PageAsync("/feeding/reactions");
        Assert.Matches("Could it be anaphylaxis\\? Phone 000.*Egg Mild Hives", Browsing.Words(look));
        Assert.Matches("(?s)href=\"#phone-first\".*id=\"phone-first\"", look);
    }
}
