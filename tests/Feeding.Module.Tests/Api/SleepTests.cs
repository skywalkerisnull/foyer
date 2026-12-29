using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Web;

namespace Feeding.Module.Tests.Api;

public class SleepTests(Containers containers)
{
    [Fact]
    public async Task Started_and_ended()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var start = new StartSleepRequest { StartTime = Rest.Ago(1.5), ClientId = Rest.NewId() };
        var sleep = await api.PostAsync<Sleep>("sleeps:start", start);
        Assert.Equal((start.StartTime, null), (sleep.StartTime, sleep.EndTime));
        // A second start, from this phone or another, is the same sleep.
        Assert.Equal(sleep.Id, (await api.PostAsync<Sleep>("sleeps:start", start)).Id);
        Assert.Equal(sleep.Id, (await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest())).Id);
        var ended = await api.PostAsync<Sleep>($"sleeps/{sleep.Id}:end");
        Assert.InRange(ended.Minutes, 89, 91);
        Assert.Equal(ended, await api.PostAsync<Sleep>($"sleeps/{sleep.Id}:end"));
        // The first start arriving again doesn't begin another.
        Assert.Equal(ended, await api.PostAsync<Sleep>("sleeps:start", start));
    }

    [Fact]
    public async Task A_finished_sleep_is_recorded_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new Sleep { StartTime = Rest.Ago(5), EndTime = Rest.Ago(4), ClientId = Rest.NewId() };
        var made = await api.PostAsync<Sleep>("sleeps", sent);
        Assert.Equal(60, made.Minutes);
        Assert.Equal(made, await api.PostAsync<Sleep>("sleeps", sent));
        var stale = made.Clone();
        made.StartTime = Rest.Ago(6);
        Assert.InRange((await api.PutAsync<Sleep>($"sleeps/{made.Id}", made)).Minutes, 119, 120);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"sleeps/{made.Id}", stale));
        await api.SendAsync<DeleteSleepResponse>(HttpMethod.Delete, $"sleeps/{made.Id}");
        Assert.Empty((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
        Assert.Equal(made.Id, (await api.PostAsync<Sleep>($"sleeps/{made.Id}:restore")).Id);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["end_time"], (await api.RefusedAsync(HttpMethod.Post, "sleeps", new Sleep { StartTime = Rest.Ago(1) })).Keys);
        Assert.Equal(["end_time"], (await api.RefusedAsync(HttpMethod.Post, "sleeps", new Sleep { StartTime = Rest.Ago(1), EndTime = Rest.Ago(2) })).Keys);
        Assert.Equal(["start_time"], (await api.RefusedAsync(HttpMethod.Post, "sleeps", new Sleep { EndTime = Rest.Ago(2) })).Keys);
        // Today's app quietly moves these; here they're refused.
        Assert.Equal(["start_time"], (await api.RefusedAsync(HttpMethod.Post, "sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(7) })).Keys);
        Assert.Equal(["start_time"], (await api.RefusedAsync(HttpMethod.Post, "sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(-1) })).Keys);
        var over = await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(2) });
        over.EndTime = null;
        Assert.Equal(["end_time"], (await api.RefusedAsync(HttpMethod.Put, $"sleeps/{over.Id}", over)).Keys);
    }

    [Fact]
    public async Task Two_started_at_once_are_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await using var other = await FeedingApp.StartAsync(containers, app.Database);
        using var one = await app.ApiAsync();
        using var two = await other.ApiAsync();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? one : two).PostAsync<Sleep>("sleeps:start", new StartSleepRequest { ClientId = Rest.NewId() })));
        Assert.Single((await one.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
    }

    /// <summary>One phone said "Asleep" with no signal, and another has recorded that sleep, or a later one, since.</summary>
    [Fact]
    public async Task A_start_that_arrives_after_the_sleep_was_recorded_opens_no_other()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(5), EndTime = Rest.Ago(3) });
        foreach (var ago in (double[])[5.1, 4, 3.5])
            Assert.Contains("already", (await api.RefusedAsync(HttpMethod.Post, "sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(ago), SaidTime = Rest.Ago(ago) }))["start_time"]);
        Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
        // Down again as soon as up is a sleep of its own.
        Assert.Null((await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(3) })).EndTime);
    }

    [Fact]
    public async Task Nor_does_the_waking_sent_after_it()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(5), EndTime = Rest.Ago(3) });
        var (page, id, at) = (await browser.PageAsync("/feeding/log/sleep"), Rest.NewId(), DateTime.UtcNow.AddHours(-4.9));
        async Task<string> SendAsync(string form, params (string, string?)[] typed)
        {
            using var answer = await browser.SubmitAsync(page, form, [("later", "true"), .. typed]);
            return Browsing.Words(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)) + Uri.UnescapeDataString(answer.Headers.Location?.ToString() ?? "");
        }

        Assert.Contains("already", await SendAsync("log-start", ("client_id", id), ("date", $"{at:yyyy-MM-dd}"), ("time", $"{at:HH:mm}"), ("ended", $"{at:O}")));
        Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps);
        using var woke = await api.PostAsync("/feeding/v1/sleeps/0:end?start_client_id=" + id, null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, woke.StatusCode);
    }

    /// <summary>With no signal for longer than what counts as just now, it's still what woke them.</summary>
    [Theory, InlineData("feed"), InlineData("nappy")]
    public async Task What_a_phone_kept_wakes_them_when_it_was_logged(string kind)
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=UTC");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(3), SaidTime = Rest.Ago(3) });
        async Task<Sleep> SendAsync(double pressed, double had)
        {
            var (page, at) = (await browser.PageAsync($"/feeding/log/{kind}"), DateTime.UtcNow.AddHours(-had));
            (string, string?)[] typed = [("pressed", $"{DateTime.UtcNow.AddHours(-pressed):O}"), ("date", $"{at:yyyy-MM-dd}"), ("time", $"{at:HH:mm}"), kind == "feed" ? ("formula", "true") : ("wet", "1")];
            var (action, fields) = Browsing.Form(page, "log-" + kind, typed);
            using var late = new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields), Headers = { { "X-Foyer-Change", Rest.NewId() } } };
            using (await browser.SendAsync(late, TestContext.Current.CancellationToken)) { }
            return (await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps[0];
        }

        // Before they fell asleep, and one put in long after it was had.
        Assert.Null((await SendAsync(4, 4)).EndTime);
        Assert.Null((await SendAsync(0.5, 2)).EndTime);
        var ended = (await SendAsync(1, 1)).EndTime;
        Assert.NotNull(ended);
        Assert.InRange((DateTime.UtcNow - ended.ToDateTime()).TotalMinutes, 58, 63);
        // A phone whose clock is behind says it was pressed before it was had: that isn't when they woke.
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.9), SaidTime = Rest.Ago(0.9) });
        Assert.Null((await SendAsync(0.7, 0.5)).EndTime);
        Assert.NotNull((await SendAsync(0.5, 0.5)).EndTime);
        // The next sleep, begun since, isn't ended by one from before it.
        await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(0.4), SaidTime = Rest.Ago(0.4) });
        Assert.Null((await SendAsync(0.7, 0.7)).EndTime);
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<Feeding.Data.FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        // No signal for so long that the sleep is over a day old when it comes, though it was a night's when it was logged.
        await db.SleepSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.StartTime, x => x.StartTime.AddHours(-30)).SetProperty(x => x.EndTime, x => x.EndTime == null ? null : x.EndTime.Value.AddHours(-30)), TestContext.Current.CancellationToken);
        var night = (await SendAsync(20, 20)).EndTime;
        Assert.NotNull(night);
        Assert.InRange((DateTime.UtcNow - night.ToDateTime()).TotalHours, 19.9, 20.1);
        Assert.Equal(kind == "feed" ? 7 : 0, (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds.Count);
    }

    /// <summary>
    /// Asleep from the evening, a dream feed logged with no signal, and "Awake now" in the morning on a phone that still says asleep. The feed
    /// ends the sleep as it arrives, but whoever was there says when they woke.
    /// </summary>
    [Theory, InlineData("feeds"), InlineData("nappies")]
    public async Task Awake_now_stands_over_an_end_that_a_late_feed_gave(string kind)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var night = await StartedAsync(api, 11);
        await LateAsync(api, kind, 8, 8);
        await LateAsync(api, kind, 4, 4);
        Assert.InRange((await OneAsync(api, night.Id)).Minutes, 179, 181);
        var woke = Rest.Ago(0.5);
        Assert.Equal(woke, (await EndAsync(api, night.Id, woke)).EndTime);
        Assert.InRange((await OneAsync(api, night.Id)).Minutes, 629, 631);
        // Somebody said that, so it stays.
        Assert.Equal(woke, (await EndAsync(api, night.Id, Rest.Ago(0.2))).EndTime);
    }

    [Fact]
    public async Task But_not_over_what_somebody_said_or_into_the_sleep_after_it()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var night = await StartedAsync(api, 11);
        await LateAsync(api, "feeds", 8, 8);
        var fixedBy = await OneAsync(api, night.Id);
        fixedBy.EndTime = Rest.Ago(7.95);
        fixedBy = await api.PutAsync<Sleep>($"sleeps/{night.Id}", fixedBy);
        Assert.Equal(fixedBy.EndTime, (await EndAsync(api, night.Id, Rest.Ago(0.5))).EndTime);

        await StartedAsync(api, 5);
        var second = (await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps.MaxBy(s => s.StartTime.Seconds)!;
        await LateAsync(api, "feeds", 4, 4);
        var ended = (await OneAsync(api, second.Id)).EndTime;
        Assert.NotNull(ended);
        await StartedAsync(api, 3);
        Assert.Equal(ended, (await EndAsync(api, second.Id, Rest.Ago(0.5))).EndTime);

        // One logged as it was had was seen to wake them by everybody.
        var last = (await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps.MaxBy(s => s.StartTime.Seconds)!;
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true });
        ended = (await OneAsync(api, last.Id)).EndTime;
        Assert.NotNull(ended);
        Assert.Equal(ended, (await EndAsync(api, last.Id, Rest.Ago(0))).EndTime);
    }

    /// <summary>"Awake now" waits for a start that's being saved, and then sees it: the first sleep doesn't run into it.</summary>
    [Fact]
    public async Task Awake_now_and_the_next_sleep_at_the_same_moment_dont_overlap()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var night = await StartedAsync(api, 11);
        await LateAsync(api, "feeds", 8, 8);
        var ended = (await OneAsync(api, night.Id)).EndTime;
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<Feeding.Data.FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var turn = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('feeding.sleep'))", TestContext.Current.CancellationToken);
        var awake = EndAsync(api, night.Id, Rest.Ago(0.5));
        await Task.WhenAny(awake, Task.Delay(1500, TestContext.Current.CancellationToken));
        Assert.False(awake.IsCompleted);
        // As the start whose turn it is saves it.
        await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(3), EndTime = Rest.Ago(2) });
        await turn.CommitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ended, (await awake).EndTime);
    }

    /// <summary>Had at seven and put in at four past with no signal; meanwhile somebody else said they've been asleep since seven.</summary>
    [Theory, InlineData("feeds"), InlineData("nappies")]
    public async Task A_late_feed_leaves_a_sleep_that_began_after_it_was_had(string kind)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var since = Rest.Ago(0.5);
        var sleep = await api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = since });
        await LateAsync(api, kind, 0.5, 0.5 - 4 / 60.0, since);
        Assert.Null((await OneAsync(api, sleep.Id)).EndTime);
    }

    private static Task<Sleep> StartedAsync(HttpClient api, double ago) => api.PostAsync<Sleep>("sleeps:start", new StartSleepRequest { StartTime = Rest.Ago(ago), SaidTime = Rest.Ago(ago) });
    private static Task<Sleep> OneAsync(HttpClient api, int id) => api.GetAsync<Sleep>($"sleeps/{id}");
    private static string Url(Google.Protobuf.WellKnownTypes.Timestamp at) => Uri.EscapeDataString(at.ToDateTime().ToString("O"));
    private static Task<Sleep> EndAsync(HttpClient api, int id, Google.Protobuf.WellKnownTypes.Timestamp at) => api.PostAsync<Sleep>($"sleeps/{id}:end?end_time={Url(at)}");

    /// <summary>One a phone kept: had and logged that many hours ago, and sent now.</summary>
    private static async Task LateAsync(HttpClient api, string kind, double had, double logged, Google.Protobuf.WellKnownTypes.Timestamp? at = null)
    {
        at ??= Rest.Ago(had);
        if (kind == "feeds") await api.PostAsync<Feed>($"feeds?logged_time={Url(Rest.Ago(logged))}", new Feed { Formula = true, Time = at });
        else await api.PostAsync<Nappy>($"nappies?logged_time={Url(Rest.Ago(logged))}", new Nappy { Wet = NappySize.Small, Time = at });
    }
}
