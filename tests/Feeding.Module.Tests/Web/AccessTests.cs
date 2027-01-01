using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Foyer;
using Google.Api;
using Google.Protobuf.Reflection;
using Grpc.AspNetCore.Server;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>Foyer's ADR-0007: an adult can take each kind of change away from someone, and they can still look.</summary>
public class AccessTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] All = ["feeding.log", "feeding.medicines", "feeding.food", "feeding.baby", "feeding.lumen", "feeding.camera", "feeding.clear"];

    /// <summary>Sam has only what's named.</summary>
    internal static async Task LeaveAsync(FeedingApp app, HttpClient browser, params string[] permissions)
    {
        using var api = await app.ApiAsync();
        using (await browser.GetAsync("/feeding/today", Ct)) { }
        var people = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray();
        var sam = people.Single(p => string.Equals(p.GetProperty("name").GetString(), "sam", StringComparison.OrdinalIgnoreCase)).GetProperty("id").GetString();
        using var changed = await api.PatchAsJsonAsync($"/v1/people/{sam}/access", new { changes = All.ToDictionary(p => p, permissions.Contains) }, Ct);
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync(Ct));
        await Task.Delay(1500, Ct); // What someone may do is a second old at most.
    }

    [Fact]
    public async Task Every_change_the_api_takes_needs_a_permission_and_looking_needs_none()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        Assert.Equal(All, new FeedingModule().Info.Permissions!.Select(p => p.Id));
        var methods = app.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/feeding/v1", StringComparison.Ordinal))
            .Select(e => (Name: e.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.Name, Policies: e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).Where(p => p != Policies.Member).ToList())).ToList();
        foreach (var (name, policies) in methods)
        {
            if (name.StartsWith("List", StringComparison.Ordinal) || name.StartsWith("Get", StringComparison.Ordinal)) Assert.Empty(policies);
            else
            {
                var what = name.EndsWith("Medicine", StringComparison.Ordinal) || name.EndsWith("FormulaSettings", StringComparison.Ordinal) ? "feeding.medicines" : name.EndsWith("Baby", StringComparison.Ordinal) ? "feeding.baby" : name is "ClearDeleted" ? "feeding.clear"
                    : name is "AddFirstFoods" || name.EndsWith("Food", StringComparison.Ordinal) || name.EndsWith("Meal", StringComparison.Ordinal) ? "feeding.food"
                    : name.EndsWith("Conversation", StringComparison.Ordinal) || name is "Ask" or "ConfirmDraft" ? "feeding.lumen" : "feeding.log";
                Assert.True(policies is [var only] && only == what, $"{name}: {string.Join(",", policies)}");
            }
        }
    }

    [Fact]
    public async Task Someone_who_may_only_look_is_offered_nothing_to_change()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var (egg, pear) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Pear"));
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id } } });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        await api.PostAsync<Event>("events", new Event { Title = "First roll", Category = EventCategory.Milestone });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Notes = "Sleepy" });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id });
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At(DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-ddTHH:mmZ")), EndTime = Rest.At(DateTime.UtcNow.AddHours(-2).ToString("yyyy-MM-ddTHH:mmZ")) });
        var eaten = await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "Australia/Sydney", FoodIds = { egg.Id } });
        var reaction = await api.PostAsync<Reaction>("reactions?time_zone=Australia/Sydney", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg.Id } });
        await LeaveAsync(app, browser);
        string[] change = ["/feeding/log/", "/feeding/timeline/feed", "/feeding/timeline/solids", "/feeding/timeline/reaction", "/feeding/timeline/dose", "/feeding/timeline/sleep", "/feeding/medicines/", "/feeding/meals/", "/feeding/foods/new", "/feeding/solids/plan/", "/feeding/solids/sitting/", "/restore\""];
        foreach (var path in (string[])["today", "timeline", "timeline?view=list&deleted=true", "more", "medicines", "medicines?deleted=true", "foods", "foods?deleted=true", $"foods/{egg.Id}", $"foods/{pear.Id}", $"foods?view=from&open=food-{pear.Id}", $"foods?view=from&open=meal-{meal.Id}", "solids", "solids/plan", "reactions", "vitamin-d", "formula", "observations", "sleep"])
        {
            var page = await browser.PageAsync("/feeding/" + path);
            var main = page[page.IndexOf("id=\"main\"", StringComparison.Ordinal)..];
            Assert.All(change, c => Assert.False(main.Contains($"href=\"{c}", StringComparison.Ordinal) || (c[^1] == '"' && main.Contains(c, StringComparison.Ordinal)), $"{path} offers {c}"));
            Assert.DoesNotContain("method=\"post\"", main);
        }

        Assert.Contains("Sleepy", await browser.PageAsync("/feeding/observations"));
        // What's found goes somewhere they can open.
        using var found = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", "r"));
        var hits = System.Text.RegularExpressions.Regex.Matches(await found.Content.ReadAsStringAsync(Ct), "href=\"(/feeding/(?:medicines|foods|meals|timeline|observations)[^\"]*)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("/feeding/medicines", hits);
        foreach (var hit in hits) await browser.PageAsync(hit);

        // Still there to read.
        Assert.Contains("Egg", await browser.PageAsync("/feeding/today"));
        Assert.Contains("Reaction recorded", await browser.PageAsync($"/feeding/foods/{egg.Id}"));
        Assert.DoesNotContain("/feeding/log/feed", await browser.PageAsync("/"));
        foreach (var path in (string[])["log/feed", "log/feed/panel", $"timeline/feed/{feed.Id}", $"timeline/reaction/{reaction.Id}", $"solids/sitting/{eaten.Servings[0].Id}", "medicines/new", $"medicines/{medicine.Id}", "foods/new", $"meals/{meal.Id}", $"solids/plan/{DateTime.UtcNow:yyyy-MM-dd}/lunch"])
        {
            using var refused = await browser.GetAsync("/feeding/" + path, Ct);
            Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{path}: {(int)refused.StatusCode}");
            if (!path.EndsWith("panel", StringComparison.Ordinal)) Assert.Contains("isn't yours to change", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)));
        }
    }

    [Fact]
    public async Task A_form_left_open_is_refused_in_words_and_changes_nothing()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Paracetamol", Active = true, IntervalHours = 4 });
        var gone = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Ibuprofen", Active = true, IntervalHours = 6 });
        using (await api.DeleteAsync($"/feeding/v1/medicines/{gone.Id}", Ct)) { }
        var egg = await api.FoodAsync("Egg");
        var (edit, list, food, formula, log, today) = (await browser.PageAsync($"/feeding/medicines/{medicine.Id}"), await browser.PageAsync("/feeding/medicines?deleted=true"), await browser.PageAsync($"/feeding/foods/{egg.Id}"),
            await browser.PageAsync("/feeding/formula"), await browser.PageAsync("/feeding/log/feed"), await browser.PageAsync("/feeding/today"));
        // Logging is left.
        await LeaveAsync(app, browser, "feeding.log");
        foreach (var (page, form) in (ValueTuple<string, string>[])[(edit, "medicine"), (edit, "delete"), (list, "undo"), (food, "food"), (food, "delete"), (formula, "formula")])
        {
            using var refused = await browser.SubmitAsync(page, form);
            Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{form}: {(int)refused.StatusCode}");
            Assert.Contains("isn't yours to change", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(["Paracetamol"], (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Select(m => m.Name));
        using var logged = await browser.SubmitAsync(log, "log-feed");
        Assert.Equal(HttpStatusCode.Redirect, logged.StatusCode);
        // Something new may be eaten, by whoever may say what was.
        using var eaten = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/solids"), "log-solids", ("new_food", "Kiwi"));
        Assert.Contains((await api.GetAsync<ListFoodsResponse>("foods")).Foods, f => f.Name == "Kiwi");
        await LeaveAsync(app, browser, "feeding.food", "feeding.medicines");
        using var late = await browser.SubmitAsync(await browser.PageAsync("/feeding/medicines/new"), "medicine", ("name", "Drops"), ("interval_hours", "4"));
        Assert.Equal(HttpStatusCode.Redirect, late.StatusCode);
        using var panel = await browser.PieceAsync(HttpMethod.Post, "/feeding/log/feed/panel", "/feeding/today", Browsing.Form(log, "log-feed").Fields);
        Assert.Contains("isn't yours to change", WebUtility.HtmlDecode(await panel.Content.ReadAsStringAsync(Ct)));
        using var kept = await browser.SubmitAsync(log, "log-feed", ("client_id", Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, kept.StatusCode);
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds);
    }

    /// <summary>The way back from a deletion is for whoever may delete.</summary>
    [Fact]
    public async Task Undo_isnt_offered_to_someone_who_may_not()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        foreach (var page in (string[])["solids", "sleep", "today", "timeline"]) Assert.Contains("/restore", await browser.PageAsync($"/feeding/{page}?done=deleted-nappy-1"));
        await LeaveAsync(app, browser, "feeding.food");
        foreach (var page in (string[])["solids", "sleep", "today", "timeline"]) Assert.DoesNotContain("/restore", await browser.PageAsync($"/feeding/{page}?done=deleted-nappy-1"));
    }
}
