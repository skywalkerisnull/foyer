using System.Net;
using System.Net.Http.Json;
using Foyer.Tests;

[assembly: AssemblyFixture(typeof(Services))]
[assembly: CaptureConsole]

namespace Foyer.IntegrationTests;

/// <summary>
/// Everything on, each part off, each alone, each stopped; an adult and a child; in one container and split. Every address is asked for
/// every time, and each answer has to be what the design says for that part's state and nothing else's.
/// </summary>
public class PartsMatrixTests(Services services)
{
    private const string Gone = "Beta isn&#x27;t available just now";

    public static TheoryData<bool> Both => [false, true];

    /// <param name="alpha">"on", "off" or "stopped".</param>
    private static async Task CheckAsync(HttpClient who, bool adult, string alpha, string beta, string situation)
    {
        bool betaOpen = adult && beta == "on", alphaOn = alpha == "on";
        async Task<(int Status, string Text)> Get(string path)
        {
            using var r = await who.GetAsync(path);
            return ((int)r.StatusCode, await r.Content.ReadAsStringAsync());
        }

        void Is(bool expected, bool actual, string what) => Assert.True(expected == actual, $"{situation}, {(adult ? "adult" : "child")}: {what} should be {expected}");

        // Home, search and needs a look always answer, with each part's share or without it.
        var home = await Get("/");
        Is(true, home.Status == 200, "Home answers");
        Is(alphaOn, home.Text.Contains("Roast chicken"), "Alpha's card");
        Is(betaOpen, home.Text.Contains("$1,284.50"), "Beta's card");
        Is(betaOpen, home.Text.Contains("Home insurance"), "Beta's bill on Home");
        Is(alpha == "stopped", home.Text.Contains("Alpha isn&#x27;t available"), "Alpha unavailable on Home");
        Is(adult && beta == "stopped", home.Text.Contains(Gone), "Beta unavailable on Home");
        Is(alpha != "off", home.Text.Contains("data-to=\"alpha\""), "Alpha in the switcher");
        Is(adult && beta != "off", home.Text.Contains("data-to=\"beta\""), "Beta in the switcher");
        Is(adult && beta != "off", home.Text.Contains("Beta"), "Beta's name anywhere on Home");

        var token = System.Text.RegularExpressions.Regex.Match((await Get("/search")).Text, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using var asked = await who.PostAsync("/search", new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("_handler", "search"), KeyValuePair.Create("q", "chicken")]));
        var search = (Status: (int)asked.StatusCode, Text: await asked.Content.ReadAsStringAsync());
        Is(true, search.Status == 200, "search answers");
        Is(alphaOn, search.Text.Contains("<strong>Roast chicken</strong>"), "search finds it");
        var attention = await Get("/attention");
        Is(betaOpen, attention.Text.Contains("Home insurance"), "the bill in needs a look");
        Is(betaOpen, (await Get("/attention/count")).Text.Contains("<b>1"), "the number on the bell");

        // Alpha's own pages, and its link to Beta.
        var plan = await Get("/alpha/plan");
        Is(true, plan.Status == (alpha switch { "on" => 200, "off" => 404, _ => 502 }), $"Alpha's page ({plan.Status})");
        if (alphaOn)
        {
            Is(true, plan.Text.Contains("This week&#x27;s dinners") || plan.Text.Contains("This week's dinners"), "Alpha's page is whole");
            Is(betaOpen, plan.Text.Contains("About $38"), "what it cost");
            Is(adult && beta == "stopped", plan.Text.Contains(Gone), "a quiet line for the cost");
            Is(adult && beta != "off", plan.Text.Contains("Beta") || plan.Text.Contains("/beta/"), "any trace of Beta on Alpha's page");
        }

        Is(true, (await Get("/alpha/notes")).Status == plan.Status, "Alpha's other page");
        var week = await Get("/beta/week");
        Is(true, week.Status == (!adult || beta == "off" ? 404 : betaOpen ? 200 : 502), $"Beta's page ({week.Status})");
        Is(!adult || beta == "off", week.Text.Contains("There&#x27;s nothing here") || week.Text.Contains("There's nothing here"), "Beta's page looks like one that isn't there");
        // Everything of Foyer's own.
        Is(true, (await Get("/people")).Status == 200, "People");
        Is(adult, (await Get("/settings")).Status == 200, "Settings");
        Is(true, (await Get("/weather")).Status == 200, "the weather");
        Is(adult, (await Get("/weather/place")).Status == 200, "where home is");
        Is(true, (await Get("/nothing-like-this")).Status == 404, "an address that isn't one");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Turned_off_takes_only_its_own_links(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, robin, api) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"), await foyer.ApiAsync("parent"));
        async Task Set(bool alpha, bool beta)
        {
            foreach (var (id, on, adults) in new[] { ("alpha", alpha, false), ("beta", beta, true) })
            {
                (await api.PutAsJsonAsync($"/v1/parts/{id}", new { on, adultsOnly = adults })).EnsureSuccessStatusCode();
            }

            await Arrangement.SettleAsync();
        }

        foreach (var (alpha, beta) in new[] { (true, true), (false, true), (true, false), (false, false), (true, true) })
        {
            await Set(alpha, beta);
            foreach (var (who, adult) in new[] { (alex, true), (robin, false) }) await CheckAsync(who, adult, alpha ? "on" : "off", beta ? "on" : "off", $"split {split}, alpha {alpha}, beta {beta}");
        }
    }

    [Theory]
    [InlineData(false, "alpha"), InlineData(true, "alpha"), InlineData(false, "beta"), InlineData(true, "beta")]
    public async Task Alone_is_as_if_the_other_never_existed(bool split, string only)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, [only]);
        await CheckAsync(await foyer.SignInAsync("alex"), true, only == "alpha" ? "on" : "off", only == "beta" ? "on" : "off", $"split {split}, {only} alone");
        await CheckAsync(await foyer.SignInAsync("child-robin"), false, only == "alpha" ? "on" : "off", only == "beta" ? "on" : "off", $"split {split}, {only} alone");
    }

    [Fact] // Split only: in one container a part can't stop by itself.
    public async Task Stopped_says_so_quietly_and_comes_back_by_itself()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        var (alex, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"));
        foreach (var stopped in new[] { "beta", "alpha" })
        {
            await foyer.StopOneAsync(stopped);
            await CheckAsync(alex, true, stopped == "alpha" ? "stopped" : "on", stopped == "beta" ? "stopped" : "on", stopped + " stopped");
            await CheckAsync(robin, false, stopped == "alpha" ? "stopped" : "on", stopped == "beta" ? "stopped" : "on", stopped + " stopped");
            await foyer.StartOneAsync(stopped);
            await Arrangement.SettleAsync();
            await CheckAsync(alex, true, "on", "on", stopped + " started again");
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_link_to_something_the_other_doesnt_publish_yet_isnt_there(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        await using var c = new Npgsql.NpgsqlConnection(foyer.Database);
        await c.OpenAsync(TestContext.Current.CancellationToken);
        // The heartbeat says it again every five seconds, so ask straight away.
        await new Npgsql.NpgsqlCommand("UPDATE home.parts SET features = '{costs.v0}' WHERE id = 'beta'", c).ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var alex = await foyer.SignInAsync("alex");
        var plan = await alex.GetStringAsync("/alpha/plan", TestContext.Current.CancellationToken);
        Assert.Contains("Roast chicken", plan);
        Assert.DoesNotContain("$38", plan);
        Assert.DoesNotContain("available just now", plan);
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", TestContext.Current.CancellationToken)).StatusCode);
    }
}
