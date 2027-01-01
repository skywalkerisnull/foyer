using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Foyer.Tests;

namespace Mise.IntegrationTests;

/// <summary>"Shop today", starting a list again, and what's got being kept for each meal (docs/mise/adr/0018).</summary>
[Collection(MiseCollection.Third)]
public class ShopTodayApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int weekOffset;

    // Every other week, as a list for some days crosses into the next.
    private static DateOnly FreshSaturday() => new DateOnly(2051, 1, 7).AddDays(14 * Interlocked.Increment(ref weekOffset));
    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd");
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
    private static string Text(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";
    private static bool Is(JsonNode? node, string name) => node?[name]?.GetValue<bool>() ?? false;
    private static string Amounts(JsonNode? item, string name) => string.Join(" + ", (item?[name]?.AsArray() ?? []).Select(a => $"{a!["quantity"]!.GetValue<double>():0.##} {Text(a, "unit")}".Trim()));

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, object body) => await ReadAsync(await client.PostAsJsonAsync("/mise/v1/" + path, body, Ct));

    /// <summary>A dish for 4 using <paramref name="lines"/>, planned for 4 that day, so its amounts are bought as written. Its entry id.</summary>
    private static async Task<string> PlanAsync(HttpClient parent, DateOnly date, params (string Name, double Quantity, string Unit)[] lines)
    {
        var recipe = Text(await PostAsync(parent, "recipes", new { title = $"Dish {Tag()}", servings = 4, ingredients = lines.Select(l => new { name = l.Name, quantity = l.Quantity, unit = l.Unit }) }), "id");
        return Text(await PostAsync(parent, "meal-entries", new { date = D(date), slot = "MEAL_SLOT_DINNER", recipeId = recipe, servings = 4 }), "id");
    }

    private static async Task<JsonNode> WeekAsync(HttpClient client, DateOnly week) => await ReadAsync(await client.GetAsync($"/mise/v1/weeks/{D(week)}/shopping-list", Ct));
    private static async Task<JsonNode> DaysAsync(HttpClient client, DateOnly from, DateOnly until) => await ReadAsync(await client.GetAsync($"/mise/v1/shopping-days?days.fromDate={D(from)}&days.untilDate={D(until)}", Ct));
    private static object Days(DateOnly from, DateOnly until) => new { fromDate = D(from), untilDate = D(until) };
    private static JsonNode? Item(JsonNode list, string name) => (list["items"]?.AsArray() ?? []).SingleOrDefault(i => Text(i, "name") == name);

    private static async Task TickAsync(HttpClient client, DateOnly week, string name, bool ticked = true, DateTimeOffset? made = null)
    {
        var item = Item(await WeekAsync(client, week), name)!;
        await PostAsync(client, $"weeks/{D(week)}/shopping-list:check", new { key = Text(item, "key"), @checked = ticked, seen = ticked ? new[] { Text(item, "seen") } : [], madeTime = made });
    }

    private async Task SqlAsync(string sql, params object[] values)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        await using var command = data.CreateCommand(sql);
        foreach (var value in values) command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = value });
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<string> SchemaAsync()
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        await using var command = data.CreateCommand("SELECT table_schema FROM information_schema.tables WHERE table_name = 'shopping_checks'");
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task What_was_got_on_saturday_isnt_bought_again_on_wednesday_and_it_says_so()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var (onions, yoghurt, leek) = ($"onions {tag}", $"yoghurt {tag}", $"leek {tag}");
        await PlanAsync(parent, saturday.AddDays(1), (onions, 1, ""));
        await PlanAsync(parent, saturday.AddDays(5), (onions, 2, ""), (yoghurt, 400, "g"));
        await TickAsync(parent, saturday, onions);
        await TickAsync(parent, saturday, yoghurt);

        // A meal planned since, in the next week: only its yoghurt is still to buy.
        await PlanAsync(parent, saturday.AddDays(8), (yoghurt, 200, "g"), (leek, 1, ""));
        var (wednesday, tuesday) = (saturday.AddDays(4), saturday.AddDays(10));
        var list = await DaysAsync(parent, wednesday, tuesday);

        Assert.Equal((D(wednesday), D(tuesday)), (Text(list, "fromDate"), Text(list, "untilDate")));
        Assert.Equal((true, "2"), (Is(Item(list, onions), "checked"), Amounts(Item(list, onions), "got")));
        Assert.Equal((false, "600 g", "200 g", "400 g"), (Is(Item(list, yoghurt), "checked"), Amounts(Item(list, yoghurt), "amounts"), Amounts(Item(list, yoghurt), "toBuy"), Amounts(Item(list, yoghurt), "got")));
        Assert.Equal("1", Amounts(Item(list, leek), "toBuy"));

        // Ticked here, it's got on the next week's own list too.
        await PostAsync(parent, "shopping-days:check", new { days = Days(wednesday, tuesday), keys = new[] { Text(Item(list, yoghurt), "key") }, @checked = true, seen = new[] { Text(Item(list, yoghurt), "seen") } });
        Assert.True(Is(Item(await WeekAsync(parent, saturday.AddDays(7)), yoghurt), "checked"));
    }

    [Fact]
    public async Task A_fresh_shop_clears_whats_got_and_still_counts_it_and_undo_puts_back_exactly_what_was_there()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var (pears, beans, corn) = ($"pears {tag}", $"beans {tag}", $"corn {tag}");
        await PlanAsync(parent, saturday.AddDays(2), (pears, 300, "g"), (beans, 2, "can"), (corn, 1, "can"));
        await TickAsync(parent, saturday, pears);
        var before = await WeekAsync(parent, saturday);

        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/mise/v1/shopping-starts", new { weekStart = D(saturday), kind = "SHOPPING_START_KIND_FRESH" }, Ct)).StatusCode);
        var start = (await PostAsync(parent, "shopping-starts", new { weekStart = D(saturday), kind = "SHOPPING_START_KIND_FRESH" }))["start"]!;
        Assert.Equal(1, start["count"]!.GetValue<int>());

        var fresh = await WeekAsync(parent, saturday);
        Assert.True(Is(Item(fresh, pears), "leftOff"));
        Assert.Equal("", Amounts(Item(fresh, pears), "toBuy"));

        // Somebody ticks something in between: it stays, and the rest is as it was.
        await TickAsync(child, saturday, beans);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync($"/mise/v1/shopping-starts/{start["number"]}:undo", new { }, Ct)).StatusCode);
        await PostAsync(parent, $"shopping-starts/{start["number"]}:undo", new { });
        var after = await WeekAsync(parent, saturday);
        Assert.Equal(Item(before, pears)!.ToJsonString(), Item(after, pears)!.ToJsonString());
        Assert.Equal(Item(before, corn)!.ToJsonString(), Item(after, corn)!.ToJsonString());
        Assert.Equal((true, false), (Is(Item(after, beans), "checked"), Is(Item(after, beans), "leftOff")));
    }

    [Fact]
    public async Task Unticking_everything_leaves_earlier_shops_and_is_undone_whole()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var (pears, beans, corn) = ($"pears {tag}", $"beans {tag}", $"corn {tag}");
        await PlanAsync(parent, saturday.AddDays(2), (pears, 300, "g"), (beans, 2, "can"), (corn, 1, "can"));
        await TickAsync(parent, saturday, pears);
        await PostAsync(parent, "shopping-starts", new { weekStart = D(saturday), kind = "SHOPPING_START_KIND_FRESH" });
        await TickAsync(parent, saturday, beans);
        var before = await WeekAsync(parent, saturday);

        var start = (await PostAsync(parent, "shopping-starts", new { weekStart = D(saturday), kind = "SHOPPING_START_KIND_UNTICKED" }))["start"]!;

        var list = await WeekAsync(parent, saturday);
        Assert.Equal((true, false), (Is(Item(list, pears), "leftOff"), Is(Item(list, beans), "checked")));

        // A tick made before it on a phone with no signal, and sent after: it was there to be unticked.
        await TickAsync(parent, saturday, corn, made: DateTimeOffset.UtcNow.AddHours(-1));
        Assert.False(Is(Item(await WeekAsync(parent, saturday), corn), "checked"));

        await PostAsync(parent, $"shopping-starts/{start["number"]}:undo", new { });
        list = await WeekAsync(parent, saturday);
        Assert.Equal(Item(before, beans)!.ToJsonString(), Item(list, beans)!.ToJsonString());
        Assert.True(Is(Item(list, corn), "checked"));
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync("/mise/v1/shopping-starts", new { days = Days(saturday.AddDays(3), saturday.AddDays(4)), kind = "SHOPPING_START_KIND_UNTICKED" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Done_for_some_days_counts_everything_or_only_whats_ticked()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var (rice, beans) = ($"rice {tag}", $"beans {tag}");
        await PlanAsync(parent, saturday.AddDays(2), (rice, 300, "g"), (beans, 2, "can"));
        await TickAsync(parent, saturday, rice);
        var days = Days(saturday, saturday.AddDays(6));

        await PostAsync(parent, "shopping-days:finish", new { days, onlyTicked = true });
        Assert.False(Is(Item(await WeekAsync(parent, saturday), beans), "checked"));

        await PostAsync(parent, "shopping-days:finish", new { days });
        var list = await DaysAsync(parent, saturday, saturday.AddDays(6));
        Assert.True(Is(Item(list, beans), "checked"));
        await PostAsync(parent, $"shopping-starts/{list["start"]!["number"]}:undo", new { });
        Assert.False(Is(Item(await WeekAsync(parent, saturday), beans), "checked"));
        Assert.Equal(HttpStatusCode.Forbidden, (await (await fixture.ApiClientAsync("child")).PostAsJsonAsync("/mise/v1/shopping-days:finish", new { days }, Ct)).StatusCode);
    }

    /// <summary>A home in the middle of a week when this version comes: Coles on, ticks and a send kept by week, and no amounts.</summary>
    [Fact]
    public async Task A_week_already_being_shopped_keeps_its_ticks_and_what_went_to_coles()
    {
        var parent = await fixture.ColesEnabledApiClientAsync("parent");
        // A Saturday the 2nd of January, clear of the other tests' weeks.
        var saturday = new DateOnly(2061, 1, 1);
        while (saturday.DayOfWeek != DayOfWeek.Saturday) saturday = saturday.AddDays(1);
        var tag = Tag();
        var (mince, leek, salt, rice) = ($"mince {tag}", $"leek {tag}", $"{tag} salt", $"rice {tag}");
        await PostAsync(parent, "product-links", new { ingredient = mince, url = "https://www.coles.com.au/product/made-up-mince-500g-7654399" });
        await PlanAsync(parent, saturday.AddDays(1), (mince, 500, "g"), (leek, 1, ""), (salt, 1, "tsp"));
        await PlanAsync(parent, saturday.AddDays(4), (mince, 500, "g"), (rice, 300, "g"));
        var schema = await SchemaAsync();
        foreach (var (name, ticked) in new[] { (leek, true), (salt, true), (rice, false) })
            await SqlAsync($"INSERT INTO {schema}.shopping_checks (week_start, item_key, checked, checked_at) VALUES ($1, $2, $3, now())", saturday, Text(Item(await WeekAsync(parent, saturday), name), "key"), ticked);
        await SqlAsync($"INSERT INTO {schema}.coles_sends (week_start, stockcode, name, quantity, sent_by, sent_at) VALUES ($1, '7654399', 'Made up mince', 2, 'made up', now())", saturday);

        var list = await WeekAsync(parent, saturday);
        Assert.Equal("https://productimages.coles.com.au/productimages/7/7654399.jpg", Text(Item(list, mince)!["product"], "imageUrl"));
        Assert.Equal("", Text(Item(await WeekAsync(await fixture.ApiClientAsync("parent"), saturday), mince)!["product"], "imageUrl")); // none with Coles off
        Assert.Equal((true, true, false), (Is(Item(list, leek), "checked"), Is(Item(list, salt), "checked"), Is(Item(list, rice), "checked")));
        Assert.Empty(list["colesTrolley"]!["lines"]?.AsArray() ?? []);
        Assert.Equal(2, Assert.Single(list["colesTrolley"]!["sent"]!.AsArray())!["quantity"]!.GetValue<int>());

        // The same for today's shop, and a meal planned since sends only its own.
        var days = await DaysAsync(parent, saturday.AddDays(1), saturday.AddDays(7));
        Assert.True(Is(Item(days, leek), "checked"));
        Assert.Empty(days["colesTrolley"]!["lines"]?.AsArray() ?? []);
        await PlanAsync(parent, saturday.AddDays(5), (mince, 500, "g"), (leek, 2, ""));
        days = await DaysAsync(parent, saturday.AddDays(1), saturday.AddDays(7));
        Assert.Equal((false, "2"), (Is(Item(days, leek), "checked"), Amounts(Item(days, leek), "toBuy")));
        Assert.Equal(1, Assert.Single(days["colesTrolley"]!["lines"]!.AsArray())!["quantity"]!.GetValue<int>());

        // Unticked with the rest, and put back with them; the old records are as they were.
        var start = (await PostAsync(parent, "shopping-starts", new { weekStart = D(saturday), kind = "SHOPPING_START_KIND_UNTICKED" }))["start"]!;
        Assert.False(Is(Item(await WeekAsync(parent, saturday), salt), "checked"));
        await PostAsync(parent, $"shopping-starts/{start["number"]}:undo", new { });
        var back = await WeekAsync(parent, saturday);
        Assert.Equal((true, "2"), (Is(Item(back, salt), "checked"), Amounts(Item(back, leek), "toBuy")));
        await using var data = Npgsql.NpgsqlDataSource.Create(fixture.Database);
        await using var count = data.CreateCommand($"SELECT count(*) FROM {schema}.shopping_checks WHERE week_start = $1 AND item_key LIKE $2");
        count.Parameters.Add(new Npgsql.NpgsqlParameter { Value = saturday });
        count.Parameters.Add(new Npgsql.NpgsqlParameter { Value = $"%{tag}%" });
        Assert.Equal(3L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task What_went_to_coles_for_a_meal_isnt_sent_again_from_another_list()
    {
        var parent = await fixture.ColesEnabledApiClientAsync("parent");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var mince = $"mince {tag}";
        await PostAsync(parent, "product-links", new { ingredient = mince, url = "https://www.coles.com.au/product/made-up-mince-500g-7654388" });
        await PlanAsync(parent, saturday.AddDays(5), (mince, 900, "g"));
        await PostAsync(parent, $"weeks/{D(saturday)}/shopping-list:sendToColes", new { });
        await PlanAsync(parent, saturday.AddDays(8), (mince, 500, "g"));

        var days = Days(saturday.AddDays(4), saturday.AddDays(10));
        Assert.EndsWith("=7654388_1", Text(await PostAsync(parent, "shopping-days:sendToColes", new { days }), "url"));
        Assert.Contains("all been sent", await (await parent.PostAsJsonAsync("/mise/v1/shopping-days:sendToColes", new { days }, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task What_was_sent_somewhere_else_isnt_taken_to_be_in_the_trolley()
    {
        var parent = await fixture.ColesEnabledApiClientAsync("parent");
        var (tag, saturday) = (Tag(), FreshSaturday());
        var mince = $"mince {tag}";
        await PostAsync(parent, "product-links", new { ingredient = mince, url = "https://www.coles.com.au/product/made-up-mince-500g-7654391" });
        await PlanAsync(parent, saturday.AddDays(5), (mince, 900, "g"));
        Assert.EndsWith("=7654391_2", Text(await PostAsync(parent, $"weeks/{D(saturday)}/shopping-list:sendToColes", new { }), "url"));

        await SqlAsync($"UPDATE {await SchemaAsync()}.shopping_sends SET sent_to = 2 WHERE stockcode = '7654391'");

        Assert.EndsWith("=7654391_2", Text(await PostAsync(parent, $"weeks/{D(saturday)}/shopping-list:sendToColes", new { }), "url"));
        Assert.Contains("all been sent", await (await parent.PostAsJsonAsync($"/mise/v1/weeks/{D(saturday)}/shopping-list:sendToColes", new { }, Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    [Setting("mise.shop_ahead")]
    public async Task Shop_today_looks_as_far_ahead_as_the_home_says()
    {
        var parent = await fixture.ApiClientAsync("parent");
        try
        {
            await ReadAsync(await parent.PutAsJsonAsync("/v1/settings/mise.shop_ahead", new { value = "3" }, Ct));
            var list = await ReadAsync(await parent.GetAsync("/mise/v1/shopping-days", Ct));
            Assert.Equal(DateOnly.Parse(Text(list, "fromDate")).AddDays(2), DateOnly.Parse(Text(list, "untilDate")));
        }
        finally
        {
            await ReadAsync(await parent.PostAsJsonAsync("/v1/settings/mise.shop_ahead:reset", new { }, Ct));
        }
    }

    [Theory]
    [InlineData("2051-03-05", "2051-03-04")]
    [InlineData("2051-03-05", "2051-05-04")]
    [InlineData("soon", "2051-03-05")]
    public async Task Days_that_make_no_sense_are_refused(string from, string until) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await (await fixture.ApiClientAsync("parent")).GetAsync($"/mise/v1/shopping-days?days.fromDate={from}&days.untilDate={until}", Ct)).StatusCode);

    [Fact]
    public async Task The_page_ticks_starts_again_and_undoes_without_script()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var tag = Tag();
        var today = DateOnly.Parse(Text(await ReadAsync(await parent.GetAsync("/mise/v1/shopping-days", Ct)), "fromDate"));
        var tea = $"tea {tag}";
        await PlanAsync(parent, today.AddDays(1), (tea, 50, "g"));
        var page = await fixture.PageClientAsync($"Shopper{tag}");
        var html = await PageAsync("/mise/shopping/today");
        Assert.Equal("Shop today", html.QuerySelector("h1")!.TextContent.Trim());

        html = await PressAsync(Row(html).QuerySelector("form")!);
        Assert.Contains("checked", Row(html).ClassList);
        html = await PressAsync(html.QuerySelector("#start-again input[value=untick]")!.Closest("form")!);
        Assert.DoesNotContain("checked", Row(html).ClassList);
        html = await PressAsync(html.QuerySelector(".shopping-started form")!);
        Assert.Contains("checked", Row(html).ClassList);

        // An address kept from days ago is for now.
        html = await PageAsync($"/mise/shopping/{D(today.AddDays(-9))}_{D(today.AddDays(-3))}");
        Assert.Equal("Shop today", html.QuerySelector("h1")!.TextContent.Trim());

        AngleSharp.Dom.IElement Row(AngleSharp.Dom.IDocument from) => from.QuerySelectorAll(".shopping-item").Single(r => r.TextContent.Contains(tea, StringComparison.Ordinal));
        async Task<AngleSharp.Dom.IDocument> PageAsync(string path)
        {
            var response = await page.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync(Ct));
        }

        async Task<AngleSharp.Dom.IDocument> PressAsync(AngleSharp.Dom.IElement form)
        {
            var fields = form.QuerySelectorAll("input[name]").Select(i => new KeyValuePair<string, string>(i.GetAttribute("name")!, i.GetAttribute("value") ?? ""));
            var response = await page.PostAsync(form.GetAttribute("action"), new FormUrlEncodedContent(fields), Ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.DoesNotContain("error=", response.Headers.Location!.ToString());
            return await PageAsync(response.Headers.Location!.ToString());
        }
    }
}
