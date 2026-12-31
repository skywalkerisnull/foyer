using System.Net.Http.Json;
using System.Text.Json;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

/// <summary>Foyer's Lumen in Feeding (Foyer's ADR-0022): what it's shown, what it may draft, and what it never may.</summary>
public class FoyersLumenTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> PostAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PostAsJsonAsync(path, body, Ct);
        var text = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, $"{path}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static Task<JsonElement> AgreeAsync(HttpClient api) => PostAsync(api, "/v1/model-parts/feeding:agree", new { sentTo = "Nobody Pty Ltd", agreed = true });

    private static async Task<JsonElement> AskAsync(HttpClient api, string text, string about = "")
    {
        var id = (await PostAsync(api, "/v1/lumen/questions", new { text, part = "feeding", about })).GetProperty("conversationId").GetString();
        for (var i = 0; i < 100; i++, await Task.Delay(100, Ct))
        {
            var talk = await api.GetFromJsonAsync<JsonElement>("/v1/lumen/conversations/" + id, Ct);
            if (talk.GetProperty("state").GetString() != "LUMEN_STATE_ANSWERING") return talk;
        }

        throw new TimeoutException("It never finished.");
    }

    private static JsonElement[] Drafts(JsonElement talk) => [.. talk.GetProperty("messages").EnumerateArray().Last().GetProperty("drafts").EnumerateArray()];
    private static Task<JsonElement> AnswerAsync(HttpClient api, JsonElement draft, object answer) => PostAsync(api, $"/v1/lumen/drafts/{draft.GetProperty("id").GetString()}:answer", answer);

    [Fact]
    public async Task The_records_asked_about_go_as_they_were_shown_and_nothing_before_a_yes()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.ForFoyer, "--Home:TimeZone=Australia/Sydney"]);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(1) });
        var egg = (await api.FoodAsync("Egg", allergen: true)).Id;
        await FoodsTests.ReactedAsync(app, egg);
        using (var refused = await api.PostAsJsonAsync("/v1/lumen/questions", new { text = "Hello", part = "feeding" }, Ct)) Assert.False(refused.IsSuccessStatusCode);
        Assert.Empty(model.Asked);

        await AgreeAsync(api);
        var seen = await api.GetFromJsonAsync<JsonElement>("/v1/lumen/subjects/feeding?about=timeline.7d", Ct);
        Assert.Contains(seen.GetProperty("lines").EnumerateArray(), l => l.GetString()!.Contains("90 mL"));
        // What nothing may suggest goes with it, whatever is asked.
        Assert.Contains(seen.GetProperty("notes").EnumerateArray(), n => n.GetString()!.StartsWith("Never suggest", StringComparison.Ordinal) && n.GetString()!.Contains("Egg"));
        var sleep = await api.GetFromJsonAsync<JsonElement>("/v1/lumen/subjects/feeding?about=chart-sleep.7d", Ct);
        Assert.DoesNotContain("90 mL", sleep.ToString());
        Assert.Empty(model.Asked);

        model.Says("One feed.");
        await AskAsync(api, "How is it going?", seen.GetProperty("seal").GetString()!);
        Assert.Contains("90 mL", Assert.Single(model.Asked).ToJsonString());
    }

    [Fact]
    public async Task What_was_reacted_to_is_never_drafted_nor_done_once_it_is()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.ForFoyer, "--Home:TimeZone=Australia/Sydney"]);
        using var api = await app.ApiAsync();
        var (egg, pear) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Pear")).Id);
        await FoodsTests.ReactedAsync(app, egg);
        await AgreeAsync(api);
        var date = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        object Plan(int food) => new { date, meal = "Lunch", foodIds = new[] { food }, mealIds = Array.Empty<int>() };

        model.Uses("list_foods", new { }).Uses("plan_solids", Plan(egg)).Uses("add_food", new { name = "Egg fingers" }).Uses("plan_solids", Plan(pear)).Says("Pear, then.");
        var draft = Assert.Single(Drafts(await AskAsync(api, "Plan lunch")));
        Assert.Contains("Pear", draft.GetProperty("says").GetString());
        Assert.Equal(2, model.Asked[^1]["messages"]!.AsArray().Count(m => m!["role"]!.ToString() == "tool" && m["content"]!.ToString().Contains("never suggested", StringComparison.Ordinal)));
        // A dose isn't among its tools at all.
        Assert.DoesNotContain(model.Asked, a => a["tools"]!.ToJsonString().Contains("\"log_dose\"", StringComparison.Ordinal));

        // One recorded since stops a draft that was fine when it was made.
        await FoodsTests.ReactedAsync(app, pear);
        Assert.Equal("LUMEN_DRAFT_STATE_OUT_OF_DATE", (await AnswerAsync(api, draft, new { yes = true })).GetProperty("state").GetString());
        Assert.Empty((await api.GetAsync<ListPlannedMealsResponse>($"plans?first={date}&last={date}")).PlannedMeals);
    }

    [Fact]
    public async Task An_event_is_put_right_before_the_yes()
    {
        await using var model = await ModelGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(containers, null, [.. model.ForFoyer, "--Home:TimeZone=Australia/Sydney"]);
        using var api = await app.ApiAsync();
        await AgreeAsync(api);
        var offered = (await api.GetFromJsonAsync<JsonElement>("/v1/lumen?part=feeding", Ct)).GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("id").GetString() == "feeding").GetProperty("starters").EnumerateArray().Select(s => s.GetProperty("text").GetString());
        Assert.Superset(new HashSet<string?> { "Log a milestone or first:", "Add a meal or food:" }, offered.ToHashSet());
        model.Uses("log_event", new { title = "First laff", category = "Milestone" }).Says("Shall I?");
        var draft = Assert.Single(Drafts(await AskAsync(api, "Log the first laugh")));
        Assert.Contains(draft.GetProperty("fields").EnumerateArray(), f => f.GetProperty("id").GetString() == "title");
        // Changed, it waits for a yes of its own.
        var changed = await AnswerAsync(api, draft, new { changes = new { title = "First laugh" } });
        Assert.Empty((await api.GetAsync<ListEventsResponse>("events")).Events);
        Assert.Equal("LUMEN_DRAFT_STATE_DONE", (await AnswerAsync(api, changed.GetProperty("instead"), new { yes = true })).GetProperty("state").GetString());
        Assert.Equal("First laugh", Assert.Single((await api.GetAsync<ListEventsResponse>("events")).Events).Title);
    }

    [Fact]
    public async Task What_is_likely_next_is_worked_out_or_said_not_to_be_known()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var none = await api.GetAsync<GetForecastResponse>("charts/forecast?time_zone=Australia/Sydney");
        Assert.Equal(["next_feed", "sleep_duration", "next_sleep", "bedtime"], none.Forecasts.Select(f => f.Kind));
        Assert.All(none.Forecasts, f => Assert.False(f.Enough));
        for (var i = 1; i <= 12; i++) await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago((i * 3) - 2) });
        var feed = (await api.GetAsync<GetForecastResponse>("charts/forecast?time_zone=Australia/Sydney")).Forecasts[0];
        Assert.Equal((true, 180), (feed.Enough, feed.TypicalMinutes));
        Assert.NotEqual("", feed.Expected);
    }
}
