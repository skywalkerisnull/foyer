using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests;

/// <summary>What the rest of Foyer shows of Feeding, in one container or with Feeding in its own.</summary>
public class FoyerTests(Containers containers)
{
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private Task<FeedingApp> StartAsync(bool split) => FeedingApp.StartAsync(containers, null, split, "--Home:TimeZone=Australia/Sydney");

    /// <summary>
    /// Until Home and "Needs a look" have Feeding. Among many tests at once its first answer can take longer than the second it's given, and then each page has to say so: one that leaves it out without
    /// a word isn't waited for.
    /// </summary>
    private static async Task AnswersAsync(HttpClient browser)
    {
        foreach (var path in new[] { "/", "/attention" })
        {
            for (var i = 0; Browsing.Words(await browser.PageAsync(path)).Contains("Feeding isn't available just now", StringComparison.Ordinal); i++)
            {
                Assert.True(i < 100, "Feeding never answered.");
                await Task.Delay(100, Ct);
            }
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Home_shows_the_last_feed_and_sleep(bool split)
    {
        await using var app = await StartAsync(split);
        var browser = await app.SignInAsync("sam");
        await AnswersAsync(browser);
        using var api = await app.ApiAsync();
        Assert.Contains("No feeds yet", Browsing.Words(await browser.PageAsync("/")));
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 110, Time = Rest.Ago(0.02) });
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest());
        var home = Browsing.Words(await browser.PageAsync("/"));
        Assert.Contains(TimeZoneInfo.ConvertTimeFromUtc(feed.Time.ToDateTime(), Sydney).ToString("HH:mm"), home);
        Assert.Contains("Formula 110 mL", home);
        Assert.Contains("Asleep", home);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Vitamin_d_needs_a_look_until_its_given(bool split)
    {
        await using var app = await StartAsync(split);
        var browser = await app.SignInAsync("sam");
        await AnswersAsync(browser);
        using var api = await app.ApiAsync();
        const string words = "Vitamin D, not given yet";
        Assert.Contains(words, Browsing.Words(await browser.PageAsync("/attention")));
        // Known by its day, so clearing today's leaves tomorrow's.
        Assert.Contains($"\"occasion\":\"{TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Sydney):yyyy-MM-dd}\"", await browser.GetStringAsync("/feeding/_parts/attention", Ct));
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true });
        Assert.DoesNotContain(words, Browsing.Words(await browser.PageAsync("/attention")));
    }

    private static async Task<string> FindAsync(HttpClient browser, string words)
    {
        using var answer = await browser.SubmitAsync(await browser.PageAsync("/search"), "search", ("q", words));
        return await answer.Content.ReadAsStringAsync(Ct);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Search_finds_medicines(bool split)
    {
        await using var app = await StartAsync(split);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Old panadeine", IntervalHours = 4 });
        var found = await FindAsync(browser, "PANAD");
        Assert.Contains($"/feeding/log/dose?medicine={medicine.Id}", found);
        Assert.Contains("Old panadeine", found);
        Assert.DoesNotContain("Panadol", Browsing.Words(await FindAsync(browser, "vitamin")));
    }

    [Fact]
    public async Task In_its_own_container_everything_still_answers()
    {
        await using var app = await StartAsync(true);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        foreach (var page in (string[])["today", "log/feed", "log/nappy", "log/sleep", "log/dose", "timeline", "timeline?view=lanes", $"timeline/feed/{feed.Id}", "log/feed/panel"]) await browser.PageAsync("/feeding/" + page);
        foreach (var file in (string[])["feeding.css", "feeding.js", "live.js", "signalr.min.js"]) await browser.PageAsync("/feeding/_assets/" + file);
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/nappy"), "log-nappy", ("wet", "1"));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/feeding/hubs/live/negotiate?negotiateVersion=1", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_child_is_shown_none_of_it()
    {
        await using var app = await StartAsync(false);
        var child = await app.SignInAsync("child-robin");
        using var api = await app.ApiAsync();
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        Assert.DoesNotContain("Panadol", Browsing.Words(await FindAsync(child, "pana")));
        foreach (var page in (string[])["/", "/attention"]) Assert.DoesNotContain("Vitamin D", Browsing.Words(await child.PageAsync(page)));
        Assert.DoesNotContain("No feeds yet", Browsing.Words(await child.PageAsync("/")));
    }
}
