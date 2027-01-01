using System.Text.Json;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>The offer of first foods, and what Feeding asks while Foyer is being set up.</summary>
public class FirstFoodsPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Dictionary<string, (string State, string Path)>> StepsAsync(HttpClient api)
    {
        string Of(JsonElement of, string what) => of.TryGetProperty(what, out var value) ? value.GetString()! : "";
        // A part that takes too long to answer isn't there: on a busy machine the first time can be.
        for (var i = 0; ; i++)
        {
            var setup = JsonDocument.Parse(await api.GetStringAsync("/v1/setup", Ct)).RootElement;
            if (Steps(setup) is var steps && (steps.Count > 0 || i == 20)) return steps;
            await Task.Delay(500, Ct);
        }

        Dictionary<string, (string State, string Path)> Steps(JsonElement setup) => setup.GetProperty("areas").EnumerateArray().Where(a => Of(a, "id") == "feeding").SelectMany(a => a.GetProperty("steps").EnumerateArray()).ToDictionary(s => Of(s, "id"), s => (Of(s, "state"), Of(s, "path")));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Ticked_ones_are_added_and_setup_knows(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, split);
        using var api = await app.ApiAsync();
        var sam = await app.SignInAsync("sam");
        Assert.Equal(["feeding.baby", "feeding.what", "feeding.first_foods"], (await StepsAsync(api)).Keys);
        Assert.Equal("/setup/part/feeding", Path(await sam.PageAsync("/setup")));
        static string Path(string html) => html.Contains("href=\"/setup/part/feeding\"", StringComparison.Ordinal) ? "/setup/part/feeding" : "";

        var page = await sam.PageAsync("/feeding/foods/first?setup=true");
        Assert.Equal(67, page.Split("name=\"names\"").Length - 1);
        Assert.Contains("can choke a baby", page, StringComparison.Ordinal);
        Assert.Contains("Made from soy", page, StringComparison.Ordinal);
        Assert.Contains("/feeding/foods/first", await sam.PageAsync("/feeding/foods"), StringComparison.Ordinal);

        async Task<string> AddAsync(params string[] names)
        {
            var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]* value=\"([^\"]+)\"").Groups[1].Value;
            using var answer = await sam.PostAsync("/feeding/foods/first/add", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("setup", "true"), .. names.Select(n => new KeyValuePair<string, string>("names", n))]), Ct);
            return answer.Headers.Location!.ToString();
        }

        Assert.Contains("problem=true", await AddAsync(), StringComparison.Ordinal);
        page = await sam.PageAsync(await AddAsync("Pear", "Egg"));
        Assert.Contains("2 foods added", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/setup\"", page, StringComparison.Ordinal);
        Assert.Equal(65, page.Split("name=\"names\"").Length - 1);

        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = "2026-11-02" });
        var steps = await StepsAsync(api);
        Assert.Equal(("SETUP_STATE_DONE", "SETUP_STATE_DONE"), (steps["feeding.baby"].State, steps["feeding.first_foods"].State));
    }

    [Fact]
    public async Task With_several_it_asks_for_whoever_has_no_date_of_birth()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", BirthDate = "2026-11-02" });
        var jay = await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() });
        var steps = await StepsAsync(api);
        Assert.Equal(("", $"/feeding/baby?baby={jay.Id}"), (steps["feeding.baby"].State.Replace("SETUP_STATE_UNSPECIFIED", "", StringComparison.Ordinal), steps["feeding.baby"].Path));
    }

    /// <summary>With solids off there's no list of foods to start.</summary>
    [Fact]
    public async Task With_solids_off_no_foods_are_offered()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await app.TurnAsync(Switches.Solids, false);
        Assert.DoesNotContain("feeding.first_foods", (await StepsAsync(api)).Keys);
    }
}
