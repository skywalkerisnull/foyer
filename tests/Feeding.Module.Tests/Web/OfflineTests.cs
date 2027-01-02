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

    /// <summary>
    /// A container can stop between recording something and saying that it's done, and the next then does it again. A dose recorded twice is two doses to whoever reads it, so each form has an id of its own from
    /// when its page was made, and is recorded once however often it comes.
    /// </summary>
    [Fact]
    public async Task What_was_recorded_as_a_container_stopped_isnt_recorded_again()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Infant paracetamol", Active = true, IntervalHours = 4 });
        async Task<int[]> CountAsync() =>
        [
            (await api.GetAsync<ListDosesResponse>($"doses?medicine_id={medicine.Id}")).Doses.Count,
            (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds.Count,
            (await api.GetAsync<ListNappiesResponse>("nappies")).Nappies.Count,
        ];

        foreach (var (page, form) in new[] { ($"dose?medicine={medicine.Id}", "log-dose"), ("feed", "log-feed"), ("nappy", "log-nappy") })
        {
            var (action, fields) = Browsing.Form(await browser.PageAsync($"/feeding/log/{page}"), form);
            if (page == "nappy") fields["wet"] = "1";
            var change = Guid.NewGuid().ToString();
            for (var time = 0; time < 2; time++)
            {
                using var answer = await browser.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", change } } }, Ct);
                // Done by this one too, and not "done before": it can't know.
                Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
                Assert.DoesNotContain("error=", answer.Headers.Location!.ToString());
                await using var data = new Npgsql.NpgsqlConnection(app.Database);
                await data.OpenAsync(Ct);
                await using var stopped = new Npgsql.NpgsqlCommand("UPDATE home.sent_changes SET under_way_at = now() - interval '1 minute'", data);
                Assert.Equal(1, await stopped.ExecuteNonQueryAsync(Ct));
            }

            await using var clear = new Npgsql.NpgsqlConnection(app.Database);
            await clear.OpenAsync(Ct);
            await new Npgsql.NpgsqlCommand("DELETE FROM home.sent_changes", clear).ExecuteNonQueryAsync(Ct);
        }

        var counted = await CountAsync();
        Assert.Equal([1, 1, 1], counted);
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

    /// <summary>
    /// An end that looks like one a late feed gave, and was somebody's own: typed with the feed, or pressed and sent with it. Only times tell them
    /// apart, so whatever is replaced is said, with what it was.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Awake_that_takes_the_place_of_another_end_says_what_it_was(bool typed)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        var (one, other) = (await app.SignInAsync("sam"), await app.SignInAsync("sam"));
        using var api = await app.ApiAsync();
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        var kept = await other.PageAsync("/feeding/log/sleep");
        var (first, last, fed) = (Rest.Ago(1), Rest.Ago(0.6), Rest.Ago(1 + (typed ? 2 : 0) / 60.0));
        if (typed)
        {
            await api.PostAsync<Sleep>($"sleeps/{sleep.Id}:end?end_time={first.ToDateTime():yyyy-MM-ddTHH:mm:ssZ}");
            await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = fed });
        }
        else
        {
            using (await SendLaterAsync(one, "sleep", "log-end", Guid.NewGuid(), ("ended", $"{first.ToDateTime():O}"))) { }
            using (await SendLaterAsync(one, "feed", "log-feed", Guid.NewGuid(), ("pressed", $"{fed.ToDateTime():O}"), ("date", $"{fed.ToDateTime():yyyy-MM-dd}"), ("time", $"{fed.ToDateTime():HH:mm}"))) { }
        }

        var was = (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime;
        var (action, fields) = Browsing.Form(kept, "log-end", ("ended", $"{last.ToDateTime():O}"));
        using var answer = await other.SendAsync(new(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } }, Ct);
        Assert.Equal(last, (await api.GetAsync<Sleep>($"sleeps/{sleep.Id}")).EndTime);
        var told = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(new Uri("http://foyer"), answer.Headers.Location!).Query);
        // Just past midnight, both were yesterday, and it says so.
        Assert.EndsWith($"{last.ToDateTime():HH:mm}. It said {was.ToDateTime():HH:mm} before.", told["said"].ToString().Replace("yesterday ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        // It was saved, so it isn't a refusal. And the way to put it back opens that sleep.
        Assert.False(told.ContainsKey("error"));
        Assert.Contains($"{last.ToDateTime():HH:mm}", await other.PageAsync(told["to"].ToString()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Awake_for_one_still_under_way_has_nothing_to_say_it_replaced()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var browser = await app.SignInAsync("sam");
        using var api = await app.ApiAsync();
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(5) });
        using var answer = await SendLaterAsync(browser, "sleep", "log-end", Guid.NewGuid(), ("ended", $"{Rest.Ago(3).ToDateTime():O}"));
        Assert.DoesNotContain("said=", answer.Headers.Location!.ToString(), StringComparison.Ordinal);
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
