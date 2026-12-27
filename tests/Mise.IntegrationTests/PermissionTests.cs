using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Mise.Server.Auth;

namespace Mise.IntegrationTests;

/// <summary>Mise's permissions (ADR-0007), each given to a child by itself: it lets them do its own things and no others.</summary>
[Collection(MiseCollection.Third)]
public class PermissionTests(MiseFixture mise)
{
    private static readonly (string Permission, string Address, object Body)[] Asked =
    [
        ("mise.plan", "/mise/v1/saved-meals", new { }),
        ("mise.recipes", "/mise/v1/recipes", new { }),
        ("mise.shopping", "/mise/v1/product-links", new { }),
        ("mise.freezer", "/mise/v1/freezer-batches", new { }),
        ("mise.kitchen", "/mise/v1/people", new { }),
    ];

    [Fact]
    public async Task Each_lets_a_child_do_its_own_things_and_no_others()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        foreach (var given in Asked)
        {
            using var child = await mise.ApiClientAsync("child", "permission-" + given.Permission);
            var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", ct)).GetProperty("personId").GetString();
            (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [given.Permission] = true } }, ct)).EnsureSuccessStatusCode();
            foreach (var (permission, address, body) in Asked)
            {
                // Nothing filled in: someone allowed is told what's missing, which changes nothing.
                var answer = await child.PostAsJsonAsync(address, body, ct);
                Assert.True((permission == given.Permission ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden) == answer.StatusCode, $"With {given.Permission}, {address} answered {(int)answer.StatusCode}");
            }
        }
    }

    private static string Day(int from) => DateTime.UtcNow.AddHours(10).AddDays(from).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A child on the pages with only these, and the token their forms carry.</summary>
    private async Task<(HttpClient Browser, string Token)> ChildWithAsync(HttpClient parent, string name, params string[] given)
    {
        var ct = TestContext.Current.CancellationToken;
        var browser = await mise.PageClientAsync("child-" + name);
        var id = (await parent.GetFromJsonAsync<JsonElement>("/v1/people", ct)).GetProperty("people").EnumerateArray().Last().GetProperty("id").GetString();
        (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = given.ToDictionary(g => g, _ => true) }, ct)).EnsureSuccessStatusCode();
        await Task.Delay(1200, ct);
        var token = System.Text.RegularExpressions.Regex.Match(await browser.GetStringAsync("/mise/pantry", ct), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        return (browser, token);
    }

    private static FormUrlEncodedContent Form(string token, params (string Name, string Value)[] fields) =>
        new(fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2)));

    private static async Task<(string Meal, string Recipe)> MealAsync(HttpClient parent)
    {
        var ct = TestContext.Current.CancellationToken;
        var recipe = (await (await parent.PostAsJsonAsync("/mise/v1/recipes", new { title = "Permission " + Guid.NewGuid().ToString("N")[..8], servings = 4, ingredients = new[] { new { name = "egg", originalText = "1 egg" } }, steps = new[] { "Boil." } }, ct))
            .Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;
        var meal = (await (await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { recipeId = recipe, date = Day(0), slot = "MEAL_SLOT_DINNER", status = "MEAL_ENTRY_STATUS_PLANNED" }, ct))
            .Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString()!;
        return (meal, recipe);
    }

    private static async Task<JsonElement> EntryAsync(HttpClient parent, string meal) =>
        (await parent.GetFromJsonAsync<JsonElement>($"/mise/v1/weeks/{Day(0)}", TestContext.Current.CancellationToken)).GetProperty("entries").EnumerateArray().First(e => e.GetProperty("id").GetString() == meal);

    [Fact]
    public async Task With_the_freezer_alone_a_cook_finished_offline_is_marked_cooked()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        var (meal, _) = await MealAsync(parent);
        var (child, token) = await ChildWithAsync(parent, "freezer", "mise.freezer");
        Assert.Contains("Mark cooked", await child.GetStringAsync("/mise/plan", ct));
        Assert.Equal(HttpStatusCode.Redirect, (await child.PostAsync($"/mise/plan/entries/{meal}/cook", Form(token, ("date", Day(0)), ("extra", "2")), ct)).StatusCode);
        var entry = await EntryAsync(parent, meal);
        Assert.True(entry.GetProperty("cooked").GetBoolean());
        Assert.Equal(2, entry.GetProperty("extraToFreeze").GetInt32());
    }

    [Fact]
    public async Task With_the_plan_alone_nothing_offered_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        var (meal, _) = await MealAsync(parent);
        var (child, _) = await ChildWithAsync(parent, "plan", "mise.plan");
        var panel = await child.GetStringAsync($"/mise/plan/entries/_didnt-happen?id={meal}&week={Day(0)}&what=leftovers", ct);
        Assert.Contains("Skip it", panel);
        Assert.DoesNotContain("Turn into leftovers", panel);
        Assert.DoesNotContain("/mise/takeaway/new", await child.GetStringAsync($"/mise/plan/{Day(0)}/_add?date={Day(0)}&slot=3&kind=takeaway", ct));
    }

    /// <summary>The page, or a queued change, may be from before it was taken away.</summary>
    [Fact]
    public async Task Without_the_freezer_a_cook_still_finishes_and_its_meal_isnt_marked()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        var (meal, recipe) = await MealAsync(parent);
        var cook = (await (await parent.PostAsJsonAsync("/mise/v1/cook-sessions", new { recipeId = recipe, mealEntryId = meal, servings = 4 }, ct)).Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetString();
        var (child, token) = await ChildWithAsync(parent, "nothing");
        var done = await child.PostAsync($"/mise/cook/sessions/{cook}/finish", Form(token, ("cooked", "on"), ("freeze", "2"), ("note", "Good")), ct);
        Assert.Contains("finished=", done.Headers.Location!.OriginalString);
        Assert.False((await EntryAsync(parent, meal)).GetProperty("cooked").GetBoolean());
        Assert.Contains("Ask an adult to mark it cooked", await child.GetStringAsync(done.Headers.Location, ct));
    }

    /// <summary>Who eats what can be someone's to change; whose sign-in is whose can't.</summary>
    [Fact]
    public async Task The_kitchen_doesnt_come_with_moving_sign_ins_or_removing_people()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = await mise.ApiClientAsync("parent");
        var id = (await parent.GetFromJsonAsync<JsonElement>("/mise/v1/people", ct)).GetProperty("people").EnumerateArray().First().GetProperty("id").GetString();
        var (child, token) = await ChildWithAsync(parent, "kitchen", "mise.kitchen");
        var panel = await child.GetStringAsync($"/mise/people/_edit?id={id}", ct);
        Assert.Contains("Portion", panel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/unlink", panel);
        Assert.DoesNotContain($"/mise/people/{id}/delete", panel);
        foreach (var act in (string[])["unlink", "link", "merge", "delete"])
        {
            var answer = await child.PostAsync($"/mise/people/{id}/{act}", Form(token), ct);
            Assert.Contains("/denied", answer.Headers.Location!.OriginalString);
        }
    }

    /// <summary>A policy nobody has heard of fails only when it's asked for, so every one named is checked here.</summary>
    [Fact]
    public void Every_policy_the_api_names_is_one_there_is_and_each_permission_is_used()
    {
        var used = typeof(MisePolicies).Assembly.GetTypes().Where(t => t.Name.EndsWith("GrpcService", StringComparison.Ordinal) || t.Name.Contains("SavedMeal", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes<AuthorizeAttribute>()).Select(a => a.Policy).ToHashSet();
        Assert.Equal(MisePolicies.All.Select(p => p.Id).Order(), used.Where(p => p is not (MisePolicies.Member or MisePolicies.Adult)).OfType<string>().Order());
    }
}
