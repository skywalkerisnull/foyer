using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

/// <summary>Forms sent later by Foyer's queue (js/offline.js), which reads any answer but a refusal, or error= in the address, as saved.</summary>
public class OfflineTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> SendLaterAsync(HttpClient browser, string kind, string form, Guid change, params (string, string?)[] typed)
    {
        var (action, fields) = Browsing.Form(await browser.PageAsync($"/feeding/log/{kind}"), form, typed);
        return await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", change.ToString() } } }, Ct);
    }

    [Fact]
    public async Task One_that_is_refused_says_why_in_its_address()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var refused = await SendLaterAsync(browser, "feed", "log-feed", Guid.NewGuid(), ("breast", null));
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Contains("error=", refused.Headers.Location!.ToString());
        using var saved = await SendLaterAsync(browser, "feed", "log-feed", Guid.NewGuid());
        Assert.DoesNotContain("error=", saved.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Awake_ends_the_sleep_when_it_was_pressed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        var pressed = Rest.Ago(3);
        using (await SendLaterAsync(browser, "sleep", "log-end", Guid.NewGuid(), ("ended", pressed.ToDateTime().ToString("O")))) { }
        Assert.Equal(pressed, (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
    }

    [Fact]
    public async Task Sent_at_once_the_servers_clock_is_the_one_believed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/log/sleep"), "log-end", ("ended", Rest.Ago(3).ToDateTime().ToString("O")))) { }
        Assert.True(DateTime.UtcNow - (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime.ToDateTime() < TimeSpan.FromMinutes(1));
    }

    [Theory, InlineData(6), InlineData(-1)]
    public async Task A_sleep_ends_after_it_began_and_not_in_the_future(double hoursAgo)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        Assert.Equal(HttpStatusCode.BadRequest, await api.StatusAsync(HttpMethod.Post, $"sleeps/{sleep.Id}:end?end_time={Rest.Ago(hoursAgo).ToDateTime():yyyy-MM-ddTHH:mm:ssZ}"));
        Assert.Null((await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
    }

    [Fact]
    public async Task Awake_for_a_sleep_someone_else_ended_says_so_but_not_when_its_only_sent_twice()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        var kept = await browser.PageAsync("/feeding/log/sleep");
        async Task<string> SendAsync(double ago)
        {
            var (action, fields) = Browsing.Form(kept, "log-end", ("ended", Rest.Ago(ago).ToDateTime().ToString("O")));
            using var answer = await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, TestContext.Current.CancellationToken);
            return Uri.UnescapeDataString(answer.Headers.Location!.ToString());
        }

        Assert.DoesNotContain("error=", await SendAsync(4));
        Assert.DoesNotContain("error=", await SendAsync(4));
        Assert.Contains("error=That sleep had already ended at", await SendAsync(1));
        Assert.Equal(60, (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).Minutes);
    }

    [Fact]
    public async Task Asleep_sent_much_later_is_measured_from_when_it_was_pressed()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var (start, pressed) = (Rest.Ago(9).ToDateTime(), Rest.Ago(8.9).ToDateTime());
        var client = Guid.NewGuid().ToString();
        using (var kept = await SendLaterAsync(browser, "sleep", "log-start", Guid.NewGuid(), ("client_id", client), ("date", start.ToString("yyyy-MM-dd")), ("time", start.ToString("HH:mm")), ("ended", pressed.ToString("O"))))
            Assert.DoesNotContain("error=", kept.Headers.Location!.ToString());
        var sleep = Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
        Assert.Equal(start.ToString("HH:mm"), sleep.StartTime.ToDateTime().ToString("HH:mm"));
        // Woken since, on the same phone, which never learnt the sleep's own number.
        using (var awake = await SendLaterAsync(browser, "sleep", "log-end", Guid.NewGuid(), ("sleep_id", ""), ("start_client", client), ("ended", Rest.Ago(6).ToDateTime().ToString("O"))))
            Assert.DoesNotContain("error=", awake.Headers.Location!.ToString());
        Assert.Equal(Rest.Ago(6).ToDateTime(), (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime.ToDateTime(), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Asleep_while_another_is_under_way_isnt_dropped_in_silence()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var kept = await browser.PageAsync("/feeding/log/sleep");
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        var (action, fields) = Browsing.Form(kept, "log-start", ("ended", DateTime.UtcNow.ToString("O")));
        using var answer = await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
        Assert.Contains("error=There was already a sleep under way", Uri.UnescapeDataString(answer.Headers.Location!.ToString()));
        Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
    }
}
