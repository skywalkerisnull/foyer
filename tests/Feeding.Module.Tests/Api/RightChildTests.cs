using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Web;
using Google.Protobuf;

namespace Feeding.Module.Tests.Api;

/// <summary>From a review for one kind of mistake only: the wrong child.</summary>
public class RightChildTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ImportRecordsResponse> LookAsync(HttpClient api, string file, int baby)
    {
        using var answer = await api.PostAsync($"feeding/v1/files:import?save=false&baby_id={baby}", new StringContent(file, Encoding.UTF8, "application/json"), Ct);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.StatusCode == HttpStatusCode.OK, text);
        return JsonParser.Default.Parse<ImportRecordsResponse>(text);
    }

    /// <summary>As the old app's file is: no children in it, and records from before they had numbers.</summary>
    [Fact]
    public async Task An_old_json_file_that_doesnt_say_whose_it_is_says_so_before_its_brought_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 9 });
        var file = JsonNode.Parse(await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC", Ct))!.AsObject();
        file.Remove("babies");
        file.Remove("medicinesForBabies");
        foreach (var row in file.Where(p => p.Value is JsonArray).SelectMany(p => p.Value!.AsArray()).OfType<JsonObject>())
        {
            row.Remove("BabyId");
            row.Remove("ClientId");
        }

        var second = await ChildrenTests.SecondAsync(api);
        var found = await LookAsync(api, file.ToJsonString(), second);
        Assert.Equal(1, found.Kinds.Sum(k => k.Added));
        Assert.Contains(found.Warnings, w => w.Contains("doesn't say whose", StringComparison.Ordinal));
    }

    /// <summary>A CSV file of a child nobody here is says so. The same child's JSON file should too.</summary>
    [Fact]
    public async Task A_json_file_of_a_child_nobody_here_is_says_so_before_its_brought_in()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await api.PostAsync<Measurement>("measurements", new Measurement { WeightKg = 9 });
        var file = JsonNode.Parse(await api.GetStringAsync($"feeding/v1/files/export?kind={(int)FileKind.Everything}&time_zone=UTC", Ct))!.AsObject();
        var child = Assert.Single(file["babies"]!.AsArray())!.AsObject();
        (child["Name"], child["ClientId"]) = ("Somebody Else", Rest.NewId());
        foreach (var row in file.Where(p => p.Value is JsonArray && p.Key != "babies").SelectMany(p => p.Value!.AsArray()).OfType<JsonObject>()) row.Remove("ClientId");
        var second = await ChildrenTests.SecondAsync(api);
        var found = await LookAsync(api, file.ToJsonString(), second);
        Assert.Equal(1, found.Kinds.Where(k => k.Name == "Measurements").Sum(k => k.Added));
        Assert.Contains(found.Warnings, w => w.Contains("nobody here is called that", StringComparison.Ordinal));
        // Called as this one is, it's theirs, though the number was given anew. Called as another is, it's refused.
        child["Name"] = "wren";
        Assert.Empty((await LookAsync(api, file.ToJsonString(), 1)).Warnings);
        using var another = await api.PostAsync($"feeding/v1/files:import?save=false&baby_id={second}", new StringContent(file.ToJsonString(), Encoding.UTF8, "application/json"), Ct);
        Assert.Contains("another child here", await another.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, another.StatusCode);
    }

    /// <summary>Another tab has gone on to another child, and then the dates are changed on this one's chart.</summary>
    [Fact]
    public async Task Choosing_dates_on_a_chart_stays_with_its_child()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var browser = await app.SignInAsync("sam");
        var html = await browser.PageAsync("/feeding/charts/medicines?range=own&from=2026-12-01&baby=1");
        var form = Regex.Match(html, "<form class=\"own\".*?</form>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(form);
        await browser.PageAsync($"/feeding/today?baby={second}");
        // As a browser sends it: only what's in the form.
        var sent = string.Join('&', Regex.Matches(form, "<input [^>]*>").Select(m => (Name: Regex.Match(m.Value, " name=\"([^\"]*)\"").Groups[1].Value, Value: Regex.Match(m.Value, " value=\"([^\"]*)\"").Groups[1].Value)).Select(f => $"{f.Name}={f.Value}"));
        var shown = await browser.PageAsync("/feeding/charts/medicines?" + sent);
        Assert.Contains("data-baby=\"1\"", shown, StringComparison.Ordinal);
    }

    /// <summary>The other was added by mistake and deleted. This one's own limit still counts, so the form has to show it.</summary>
    [Fact]
    public async Task A_childs_own_limits_can_be_seen_and_changed_once_theyre_the_only_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        var medicine = await api.PostAsync<Medicine>("medicines?baby_id=1", new Medicine { Name = "Panadol", IntervalHours = 8, Active = true });
        medicine.ForBaby.IntervalHours = 4;
        await api.PutAsync<Medicine>($"medicines/{medicine.Id}?baby_id=1", medicine);
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Delete, $"babies/{second}"));
        Assert.Equal(4, (await api.GetAsync<Medicine>($"medicines/{medicine.Id}")).ForBaby.Limits.IntervalHours);
        var browser = await app.SignInAsync("sam");
        Assert.Contains("name=\"own_interval_hours\"", await browser.PageAsync($"/feeding/medicines/{medicine.Id}"), StringComparison.Ordinal);
        // One without any is asked as before.
        var plain = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Nurofen", IntervalHours = 6, Active = true });
        Assert.DoesNotContain("name=\"own_interval_hours\"", await browser.PageAsync($"/feeding/medicines/{plain.Id}"), StringComparison.Ordinal);
    }

    /// <summary>One child in the body and another in the address.</summary>
    [Fact]
    public async Task A_child_said_twice_differently_is_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var second = await ChildrenTests.SecondAsync(api);
        using var answer = await api.PostAsync($"feeding/v1/sleeps:start?baby_id={second}", new StringContent("""{"babyId":1}""", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
    }
}
