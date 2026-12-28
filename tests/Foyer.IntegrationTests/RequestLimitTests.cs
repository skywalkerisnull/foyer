using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Foyer.Tests;

/// <summary>Limits on how fast requests may come (ADR-0019, step 7), as the proxy in front passes them on.</summary>
public sealed class RequestLimitTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Least = ["--Home:RateRequests=600", "--Home:RateSignedOut=120", "--Home:RateSignIn=10", "--Home:RateAssistants=60"];

    private static HttpClient From(HttpClient http, string address)
    {
        http.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        return http;
    }

    private static async Task<List<HttpResponseMessage>> AskAsync(HttpClient http, string path, int times)
    {
        List<HttpResponseMessage> all = [];
        foreach (var some in Enumerable.Range(0, times).Chunk(20)) all.AddRange(await Task.WhenAll(some.Select(_ => http.GetAsync(path, Ct))));
        return all;
    }

    private static int Refused(IEnumerable<HttpResponseMessage> all) => all.Count(a => a.StatusCode == HttpStatusCode.TooManyRequests);

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_flood_from_outside_is_turned_away_and_the_home_goes_on(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Least);
        using var alex = From(await foyer.SignInAsync("alex"), "203.0.113.7");
        using var stranger = From(foyer.NewBrowser(), "203.0.113.7");
        var flood = await AskAsync(stranger, "/v1/parts", 200);
        Assert.InRange(Refused(flood), 1, 80);
        var no = flood.First(a => a.StatusCode == HttpStatusCode.TooManyRequests);
        Assert.True(no.Headers.RetryAfter?.Delta >= TimeSpan.FromSeconds(1));
        Assert.True(no.Headers.Contains("X-Foyer"));
        Assert.Equal(8, (await no.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetInt32());
        // The same address, signed in: a page, which asks its own API several things, and isn't counted for them.
        Assert.Equal(0, Refused(await AskAsync(alex, "/", 40)));
        // Nor can it keep anyone there from signing in: not with the count for the address, nor by asking for the way back.
        using var picture = From(foyer.NewBrowser(), "203.0.113.7");
        picture.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "image");
        Assert.True(Refused(await AskAsync(picture, "/", 40)) > 20);
        foreach (var none in await AskAsync(picture, "/signin-oidc", 40))
        {
            Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
            Assert.Empty(await none.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(0, Refused(await AskAsync(stranger, "/signin-oidc", 40)));
        using var robin = await foyer.SignInAsync("child-robin", on: From(foyer.NewBrowser(), "203.0.113.7"));
        Assert.Equal(HttpStatusCode.OK, (await robin.GetAsync("/", Ct)).StatusCode);
    }

    /// <summary>From browsers that did begin one, the way back is counted by itself.</summary>
    [Fact]
    public async Task Signing_in_over_and_over_is_turned_away()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Least);
        using var browser = From(foyer.NewBrowser(), "203.0.113.7");
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/", Ct)).StatusCode);
        var tries = await AskAsync(browser, "/signin-oidc", 40);
        Assert.InRange(Refused(tries), 20, 30);
        var no = tries.First(a => a.StatusCode == HttpStatusCode.TooManyRequests);
        Assert.Equal("GET", no.Headers.GetValues("X-Foyer-Refused").Single());
        Assert.Contains("Try again</a>", await no.Content.ReadAsStringAsync(Ct));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task An_assistant_that_runs_away_leaves_its_person_alone(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Least);
        using var helper = From(await foyer.AssistantAsync("parent"), "203.0.113.7");
        using var parent = From(await foyer.ApiAsync("parent"), "203.0.113.7");
        helper.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Assert.InRange(Refused(await AskAsync(helper, "/mcp", 120)), 30, 60);
        Assert.Equal(0, Refused(await AskAsync(parent, "/v1/parts", 100)));
    }

    /// <summary>What a phone does that has been away: everything it kept, at once.</summary>
    [Fact]
    public async Task As_its_built_in_a_busy_home_never_meets_one()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        foreach (var who in new[] { "alex", "child-robin" })
        {
            using var http = From(await foyer.SignInAsync(who), "203.0.113.7");
            Assert.Equal(0, Refused(await AskAsync(http, "/alpha/plan", 400)));
        }
    }
}
