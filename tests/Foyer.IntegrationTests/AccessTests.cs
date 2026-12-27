using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>ADR-0007: an adult says what each person may open and do, and it holds wherever a part runs.</summary>
public sealed class AccessTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    [Theory, MemberData(nameof(Both))]
    public async Task A_permission_is_given_and_taken_away_per_person(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        // To begin with: what the part says of children.
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.PostAsJsonAsync("/alpha/v1/notes", "one", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await parent.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);

        var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        var changed = await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.menu"] = true, ["alpha.notes"] = false } }, Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/alpha/v1/notes", "two", Ct)).StatusCode);
        // Theirs to see, and nobody else's to change or, for a child, to ask about.
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.notes"] = true } }, Ct)).StatusCode);
        var other = (await parent.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync($"/v1/people/{other}/access", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_closed_to_one_adult_isnt_there_for_them_and_is_for_the_other(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        using var api = await foyer.ApiAsync("parent");
        var people = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("id").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await gran.GetAsync("/beta/week", Ct)).StatusCode);

        await api.PatchAsJsonAsync($"/v1/people/{people["gran"]}/access", new { changes = new Dictionary<string, bool> { ["beta"] = false } }, Ct);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await gran.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.DoesNotContain("/beta/", await gran.GetStringAsync("/", Ct));
        Assert.DoesNotContain("insurance", await gran.GetStringAsync("/attention", Ct));
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Contains("/beta/", await alex.GetStringAsync("/", Ct));
        // Still in Settings: an adult manages the parts, their own to open or not.
        Assert.Contains("Beta", await gran.GetStringAsync("/settings", Ct));
    }

    [Fact]
    public async Task What_cant_be_allowed_is_refused_and_nothing_else_is_changed()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        foreach (var wrong in (string[])["beta", "alpha.nothing", "people"])
        {
            var answer = await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.menu"] = true, [wrong] = true } }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        }

        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_persons_page_has_a_switch_for_each_and_pages_follow_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var robin = await foyer.SignInAsync("child-robin");
        Assert.DoesNotContain("Change the menu", await robin.GetStringAsync("/alpha/notes", Ct));
        using var api = await foyer.ApiAsync("parent");
        var id = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString()!.StartsWith("child", StringComparison.Ordinal)).GetProperty("id").GetString()!;
        var page = await alex.GetStringAsync("/people/" + id, Ct);
        Assert.Contains("Change the menu", page);
        Assert.Contains("For adults only, in Settings", page);

        var token = System.Text.RegularExpressions.Regex.Match(page, "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        var saved = await alex.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("id", id), new("shown", "alpha"), new("on", "alpha"), new("shown", "alpha.menu"), new("on", "alpha.menu"), new("shown", "alpha.notes")]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        await Arrangement.SettleAsync();
        Assert.Contains("Change the menu", await robin.GetStringAsync("/alpha/notes", Ct));
    }
}
