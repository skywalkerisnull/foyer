using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests;

/// <summary>Saving, deleting and undoing something opened from a list goes back to what that list showed.</summary>
public class BackToTheListTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Shown = "/feeding/foods?view=list&show=allergens&sort=-times";

    private static async Task<string> SendAsync(HttpClient browser, string page, string handler, params (string Name, string Value)[] with)
    {
        var (action, fields) = Browsing.Form(await browser.PageAsync(page), handler);
        foreach (var (name, value) in with) fields[name] = value;
        using var answer = await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        return Path(answer);
    }

    private static string Path(HttpResponseMessage answer) => answer.Headers.Location is { IsAbsoluteUri: true } all ? all.PathAndQuery : answer.Headers.Location!.ToString();
    private static string Link(string page, string to) => WebUtility.HtmlDecode(page.Split("href=\"").Skip(1).Select(a => a[..a.IndexOf('"')]).First(a => a.StartsWith(to, StringComparison.Ordinal)));

    [Fact]
    public async Task A_food_saved_deleted_and_put_back_keeps_what_the_list_showed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg", allergen: true);
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Omelette", Foods = { new MealFood { FoodId = egg.Id } } });
        var browser = await app.SignInAsync("sam");
        var list = await browser.PageAsync(Shown);
        var food = Link(list, $"/feeding/foods/{egg.Id}");
        Assert.Contains("list=", food, StringComparison.Ordinal);
        var page = await browser.PageAsync(food);
        // Up, Cancel, and on to another and back.
        Assert.True(page.Split($"href=\"{WebUtility.HtmlEncode(Shown)}\"").Length >= 3, "Up and Cancel both go back to it.");
        Assert.Contains("list=", Link(page, $"/feeding/meals/{meal.Id}"), StringComparison.Ordinal);

        Assert.Equal(Shown + "&done=saved", await SendAsync(browser, food, "food", ("name", "Eggs")));
        var gone = await SendAsync(browser, food, "delete");
        Assert.Equal(Shown + $"&done=deleted-food-{egg.Id}", gone);
        Assert.Equal(Shown + "&done=restored", await SendAsync(browser, gone, "undo"));
        Assert.Equal(Shown + "&done=saved", await SendAsync(browser, Link(list, $"/feeding/meals/{meal.Id}"), "recipe", ("name", "Omelettes")));
        Assert.Equal(Shown + "&done=saved", await SendAsync(browser, Link(list, "/feeding/foods/new"), "food", ("name", "Milk")));
        // Logged from its own page, the way back is still there.
        var logged = await SendAsync(browser, food, "log-now", ("what", $"food-{egg.Id}"));
        Assert.StartsWith($"/feeding/foods/{egg.Id}?", logged, StringComparison.Ordinal);
        Assert.Contains($"href=\"{WebUtility.HtmlEncode(Shown)}\"", await browser.PageAsync(logged), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_one_keeps_its_client_id_with_a_list_to_go_back_to()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/foods/new?list=view%3Dlist"), "food");
        Assert.True(Guid.TryParse(fields["client_id"], out _));
        fields["name"] = "Pear";
        for (var twice = 0; twice < 2; twice++) (await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct)).Dispose();
        using var api = await app.ApiAsync();
        Assert.Single((await api.GetAsync<ListFoodsResponse>("foods")).Foods);
    }

    /// <summary>A phone that got no answer sends the same form again: the id in it has to be there, and has to be passed on.</summary>
    [Fact]
    public async Task Every_form_that_adds_something_has_an_id_and_one_sent_again_adds_nothing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.FoodAsync("Egg");
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Drops", IntervalHours = 1, Active = true });
        var browser = await app.SignInAsync("sam");
        foreach (var (page, form) in new[] { ("log/feed", "log-feed"), ("log/nappy", "log-nappy"), ("log/sleep", "log-start"), ("log/sleep", "log-past"), ("log/dose", "log-dose"), ("log/measurement", "log-measurement"),
            ("log/event", "log-event"), ("log/solids", "log-solids"), ("log/reaction", "log-reaction"), ("foods/new", "food"), ("meals/new", "recipe"), ("medicines/new", "medicine") })
        {
            Assert.True(Guid.TryParse(Browsing.Form(await browser.PageAsync("/feeding/" + page), form).Fields.GetValueOrDefault("client_id"), out _), $"{form} sends no id.");
        }

        var (action, fields) = Browsing.Form(await browser.PageAsync("/feeding/medicines/new"), "medicine", ("name", "Panadol"), ("interval_hours", "4"));
        for (var twice = 0; twice < 2; twice++)
        {
            using var answer = await browser.PostAsync(action, new FormUrlEncodedContent(fields), Ct);
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        }

        Assert.Equal(["Drops", "Panadol"], (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Select(m => m.Name).Order());
    }

    [Theory, InlineData("https://elsewhere.example/"), InlineData("//elsewhere.example"), InlineData("view=list&done=https://elsewhere.example/&x=1"), InlineData("\r\nSet-Cookie: a=b")]
    public async Task The_way_back_only_ever_leads_to_the_list(string list)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var browser = await app.SignInAsync("sam");
        var to = await SendAsync(browser, $"/feeding/foods/{egg.Id}?list={Uri.EscapeDataString(list)}", "food");
        Assert.StartsWith("/feeding/foods?", to, StringComparison.Ordinal);
        Assert.EndsWith("done=saved", to, StringComparison.Ordinal);
        Assert.DoesNotContain("elsewhere", to, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_an_older_record_leaves_the_timeline_showing_the_same_days()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var older = await api.PostAsync<Event>("events", new Event { Title = "Rolled", Category = EventCategory.Milestone, Time = Rest.Ago(75) });
        var oldest = await api.PostAsync<Event>("events", new Event { Title = "Smiled", Category = EventCategory.Milestone, Time = Rest.Ago(24 * 40) });
        var browser = await app.SignInAsync("sam");
        var list = await browser.PageAsync("/feeding/timeline?view=list&days=30");
        var entry = Link(list, $"/feeding/timeline/event/{older.Id}");
        var gone = await SendAsync(browser, entry, "delete");
        Assert.Equal($"/feeding/timeline?days=30&view=list&done=deleted-event-{older.Id}", gone);
        Assert.Equal("/feeding/timeline?days=30&view=list&done=restored", await SendAsync(browser, gone, "undo"));
        // The sheet's form goes to the same place.
        using var sheet = await browser.PieceAsync(HttpMethod.Get, entry.Replace("?", "/panel?", StringComparison.Ordinal), "/feeding/timeline");
        Assert.DoesNotContain("day=2", await sheet.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // One that wasn't among them, opened from a search, is still gone to.
        Assert.Contains("day=2", await SendAsync(browser, $"/feeding/timeline/event/{oldest.Id}?view=list", "log-event", ("title", "Smiled!")), StringComparison.Ordinal);
    }
}
