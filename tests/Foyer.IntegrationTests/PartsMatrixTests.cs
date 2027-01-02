using System.Net;
using System.Net.Http.Json;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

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

        // What Alpha puts round its pages is on them and nowhere else.
        foreach (var path in new[] { "/", "/people", "/attention", "/beta/week", "/nothing-like-this", "/denied" })
        {
            var other = (await Get(path)).Text;
            Is(false, other.Contains("Dinner at six") || other.Contains("The kitchen") || other.Contains("class=\"above\"") || other.Contains("class=\"beside\""), $"Alpha's surroundings on {path}");
        }

        // Alpha's own pages, and its link to Beta.
        var plan = await Get("/alpha/plan");
        Is(true, plan.Status == (alpha switch { "on" => 200, "off" => 404, _ => 502 }), $"Alpha's page ({plan.Status})");
        if (alphaOn)
        {
            Is(true, plan.Text.Contains("This week&#x27;s dinners") || plan.Text.Contains("This week's dinners"), "Alpha's page is whole");
            Is(true, plan.Text.Contains("Dinner at six") && plan.Text.Contains("The kitchen"), "what Alpha puts round its pages");
            Is(true, plan.Text.Contains("href=\"/alpha/soon\""), "a page under the open tab");
            Is(adult, plan.Text.Contains("href=\"/alpha/plan/menu\""), "a page under the tab that needs a permission");
            var notes = (await Get("/alpha/notes")).Text;
            Is(true, notes.Contains("The kitchen") && !notes.Contains("href=\"/alpha/soon\""), "another tab without the first one's pages");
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
        Is(true, (await Get("/settings")).Status == 200, "Settings");
        Is(adult, (await Get("/settings/changes")).Status == 200, "past changes");
        Is(false, (await Get("/running")).Status == 200, "Running Foyer, which nobody is named for");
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

    /// <summary>The refused page has no more of the part round it than in it.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_not_let_in_gets_nothing_a_part_puts_round_its_pages(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, robin, api) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"), await foyer.ApiAsync("parent"));
        string[] round = ["class=\"above\"", "Dinner at six", "class=\"beside\"", "The kitchen", "href=\"/alpha/soon\""];
        async Task<(HttpStatusCode Status, string[] Has)> GetAsync(HttpClient who, string path)
        {
            using var page = await who.GetAsync(path, TestContext.Current.CancellationToken);
            var text = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return (page.StatusCode, [.. round.Where(text.Contains)]);
        }

        Assert.Equal(round, (await GetAsync(robin, "/alpha/plan")).Has);
        (await api.PutAsJsonAsync("/v1/parts/alpha", new { on = true, adultsOnly = true }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        foreach (var path in new[] { "/alpha/plan", "/alpha/soon", "/alpha/plan/menu", "/alpha/nothing-like-this" })
        {
            var (status, has) = await GetAsync(robin, path);
            Assert.Equal(HttpStatusCode.NotFound, status);
            Assert.Empty(has);
        }

        Assert.Equal(round, (await GetAsync(alex, "/alpha/plan")).Has);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_a_part_puts_round_its_pages_cant_take_them_down(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var (alex, api) = (await foyer.SignInAsync("alex"), await foyer.ApiAsync("parent"));
        foreach (var motto in new[] { "break", "dawdle", "" })
        {
            (await api.PutAsJsonAsync("/v1/settings/alpha.motto", new { value = motto }, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
            // A container of its own looks for changed settings every two seconds.
            var text = "";
            for (var i = 0; i < 30 && (text.Length == 0 || text.Contains("Dinner at six") != (motto.Length == 0)); i++)
            {
                if (i > 0) await Task.Delay(200, TestContext.Current.CancellationToken);
                var took = System.Diagnostics.Stopwatch.StartNew();
                using var plan = await alex.GetAsync("/alpha/plan", TestContext.Current.CancellationToken);
                text = await plan.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.OK, plan.StatusCode);
                Assert.True(took.Elapsed < TimeSpan.FromSeconds(8), $"'{motto}' held the page up for {took.Elapsed}.");
                Assert.Contains("Roast chicken", text);
                Assert.Contains("The kitchen", text);
            }

            Assert.Equal(motto.Length == 0, text.Contains("Dinner at six"));
            Assert.Equal(motto.Length == 0, text.Contains("class=\"above\""));
        }
    }

    /// <summary>At the second it usually is: everywhere else here the wait is longer, so that a busy machine isn't taken for a part that's gone.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Slow_with_its_card_its_left_out_quietly_and_comes_back(bool split)
    {
        var card = new HeldCard();
        await using var foyer = await Arrangement.StartAsync(services, split, null, null, s => s.AddSingleton<IStartupFilter>(card), "--Home:PartAnswer=1000");
        var alex = await foyer.SignInAsync("alex");
        // Beta may be slow too, the first time, on a busy machine.
        var home = await HomeWithAsync("$1,284.50");
        Assert.Contains("Alpha isn&#x27;t available just now", home);
        Assert.DoesNotContain("Roast chicken", home);
        Assert.Contains("data-to=\"alpha\"", home);

        card.Let.SetResult();
        home = await HomeWithAsync("Roast chicken");
        Assert.DoesNotContain("Alpha isn&#x27;t available", home);

        async Task<string> HomeWithAsync(string what)
        {
            var text = "";
            for (var i = 0; i < 20 && !text.Contains(what); i++)
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                text = await alex.GetStringAsync("/", TestContext.Current.CancellationToken);
                Assert.True(took.Elapsed < TimeSpan.FromSeconds(4.5), $"Home took {took.Elapsed}.");
            }

            Assert.Contains(what, text);
            return text;
        }
    }

    /// <summary>Alpha's card, kept back until it's let go.</summary>
    private sealed class HeldCard : IStartupFilter
    {
        public TaskCompletionSource Let { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, go) =>
            {
                if (context.Request.Path == "/alpha/_parts/card") await Let.Task.WaitAsync(context.RequestAborted);
                await go(context);
            });
            next(app);
        };
    }

    [Fact] // Split only: in one container a part can't stop by itself.
    public async Task Stopped_says_so_quietly_and_comes_back_by_itself()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, "--Logging:LogLevel:Foyer.Host.Parts=Warning");
        var (alex, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"));
        foreach (var stopped in new[] { "beta", "alpha" })
        {
            await foyer.StopOneAsync(stopped);
            await CheckAsync(alex, true, stopped == "alpha" ? "stopped" : "on", stopped == "beta" ? "stopped" : "on", stopped + " stopped");
            await CheckAsync(robin, false, stopped == "alpha" ? "stopped" : "on", stopped == "beta" ? "stopped" : "on", stopped + " stopped");
            await foyer.StartOneAsync(stopped);
            // It answers before it has said that it's running, and on a busy machine that can take longer than what's known of the parts is kept.
            await using (var data = Npgsql.NpgsqlDataSource.Create(foyer.Database))
            {
                await using var says = data.CreateCommand($"SELECT seen_at IS NOT NULL FROM home.parts WHERE id = '{stopped}'");
                for (var i = 0; i < 300 && await says.ExecuteScalarAsync(TestContext.Current.CancellationToken) is not true; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
                Assert.True(await says.ExecuteScalarAsync(TestContext.Current.CancellationToken) is true, $"{stopped} never said that it's running");
            }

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
        // Said by a newer container of it, so the heartbeat here doesn't say the real one again. What's kept of the parts from before that is let go first.
        await new Npgsql.NpgsqlCommand("UPDATE home.parts SET features = '{costs.v0}', instance = gen_random_uuid(), started_at = now() + interval '1 hour', seen_at = now() + interval '1 hour' WHERE id = 'beta'", c).ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await Arrangement.SettleAsync();
        var alex = await foyer.SignInAsync("alex");
        var plan = await alex.GetStringAsync("/alpha/plan", TestContext.Current.CancellationToken);
        Assert.Contains("Roast chicken", plan);
        Assert.DoesNotContain("$38", plan);
        Assert.DoesNotContain("available just now", plan);
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", TestContext.Current.CancellationToken)).StatusCode);
    }
}
