using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Calendar;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>What only whoever runs Foyer sets, where it takes a database, a page or another container to see it.</summary>
public class ServerSettingsTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private static async Task<object?> SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>The time, or as much later as is said.</summary>
    private sealed class Later : TimeProvider
    {
        public TimeSpan By { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + By;
        public override long GetTimestamp() => base.GetTimestamp() + (long)(By.TotalSeconds * TimestampFrequency);
    }

    /// <summary>The time, and how long each wait was asked for.</summary>
    private sealed class Waits : TimeProvider
    {
        public ConcurrentQueue<TimeSpan> All { get; } = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            All.Enqueue(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    [Theory, MemberData(nameof(Both))]
    [Setting("home.part_answer")]
    public async Task A_page_waits_for_a_part_as_long_as_was_said(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, "--Alpha:Slow=30", "--Home:PartAnswer=4000");
        var alex = await foyer.SignInAsync("alex");
        await alex.GetStringAsync("/alpha/notes", Ct);
        // The shell writes down what its files say, and a part that started sooner has it at its next look.
        if (split) await Task.Delay(new Chosen().Get(ServerSettings.SettingsLook) + TimeSpan.FromSeconds(1), Ct);
        var took = Stopwatch.StartNew();
        Assert.Contains("Beta isn&#x27;t available just now", await alex.GetStringAsync("/alpha/plan", Ct), StringComparison.Ordinal);
        // A second, usually.
        Assert.InRange(took.Elapsed.TotalSeconds, 3.8, 8);
    }

    [Fact]
    [Setting("home.parts_kept"), Setting("home.parts_make_do")]
    public async Task What_was_last_known_of_the_parts_does_for_as_long_as_was_said()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:PartsKept=4000", "--Home:PartsMakeDo=00:01:00");
        var clock = new Later();
        // One of its own, so that nothing else asks it first.
        var parts = ActivatorUtilities.CreateInstance<PartsStore>(foyer.Front.Services, clock);
        Assert.True(await parts.IsOnAsync("alpha", Ct));
        await SqlAsync(foyer, "UPDATE home.parts SET is_on = false WHERE id = 'alpha'");
        clock.By = TimeSpan.FromSeconds(2);
        Assert.True(await parts.IsOnAsync("alpha", Ct));
        clock.By = TimeSpan.FromSeconds(5);
        Assert.False(await parts.IsOnAsync("alpha", Ct));

        await SqlAsync(foyer, "ALTER TABLE home.parts RENAME TO parts_away");
        clock.By = TimeSpan.FromSeconds(50);
        Assert.False(await parts.IsOnAsync("alpha", Ct));
        clock.By = TimeSpan.FromSeconds(70);
        await Assert.ThrowsAsync<PartsUnknownException>(() => parts.IsOnAsync("alpha", Ct));
        await SqlAsync(foyer, "ALTER TABLE home.parts_away RENAME TO parts");
    }

    [Fact]
    [Setting("home.lumen_answer"), Setting("home.lumen_names_wait"), Setting("home.calendar_wait")]
    public async Task Each_wait_is_as_long_as_was_said()
    {
        var waits = new Waits();
        await using var foyer = await Arrangement.StartAsync(services, false, null, null, s => s.AddSingleton<TimeProvider>(waits),
            [.. Arrangement.WithLumen, "--Lumen:Answer=00:03:01", "--Lumen:NamesWait=00:00:07", "--Home:CalendarWait=00:00:09"]);
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PostAsJsonAsync("/v1/model-parts/alpha:agree", new { sentTo = "Nobody Pty Ltd", agreed = true }, Ct)).EnsureSuccessStatusCode();
        (await parent.PostAsJsonAsync("/v1/lumen/questions", new { text = "Anything?", part = "alpha" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 100 && foyer.Gateway.Asked.IsEmpty; i++) await Task.Delay(100, Ct);
        Assert.Contains(TimeSpan.FromSeconds(181), waits.All);
        Assert.Contains(TimeSpan.FromSeconds(7), waits.All);

        foyer.Outside.Calendars["/a.ics"] = (HttpStatusCode.OK, "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n");
        var added = await (await parent.PostAsJsonAsync("/v1/calendars", new { address = "https://calendars.example/a.ics", name = "Mine", sharing = 1 }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        (await parent.PatchAsJsonAsync("/v1/calendars/" + added.GetProperty("id").GetString(), new { sharing = 3 }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains(TimeSpan.FromSeconds(9), waits.All);
    }

    [Fact]
    [Setting("home.calendar_refresh")]
    public async Task Calendars_are_read_as_often_as_was_said()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:CalendarRefresh=00:06:00");
        foyer.Outside.Graph.Add(("me/calendars/main=/calendarView", """{"value":[]}"""));
        foyer.Outside.Graph.Add(("me/calendars?", """{"value":[{"id":"main=","name":"Calendar","isDefaultCalendar":true,"owner":{"address":"alex@example.com"}}]}"""));
        var alex = await foyer.SignInAsync("alex");
        await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct);
        var clock = new Later();
        var watch = new CalendarWatch(foyer.Front.Services.GetRequiredService<IServiceScopeFactory>(), foyer.Front.Services.GetRequiredService<ISettings>(), clock, NullLogger<CalendarWatch>.Instance);
        async Task<bool> ReadsAsync(double minutes)
        {
            clock.By = TimeSpan.FromMinutes(minutes);
            // The one of Foyer's own reads again only after as long.
            var before = foyer.Outside.GraphAsked.Count;
            await watch.RoundAsync(Ct);
            return foyer.Outside.GraphAsked.Count > before;
        }

        Assert.True(await ReadsAsync(0));
        Assert.False(await ReadsAsync(5));
        // A quarter of an hour, usually.
        Assert.True(await ReadsAsync(6.5));
    }

    [Fact]
    [Setting("home.devices_each"), Setting("home.push_life"), Setting("home.notices_sent_kept")]
    public async Task How_many_devices_how_long_one_waits_and_whats_remembered()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:DevicesEach=1", "--Home:PushLife=02:00:00", "--Home:NoticesSentKept=10");
        using var adult = await foyer.ApiAsync("parent");
        async Task<HttpResponseMessage> AddAsync(string name) => await adult.PostAsJsonAsync("/v1/push-devices",
            new { endpoint = "https://push.example.com/" + name, p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM", auth = "tBHItJI5svbpez7KI4CCXg" }, Ct);
        (await AddAsync("a")).EnsureSuccessStatusCode();
        using (var refused = await AddAsync("b")) Assert.Contains("1 device", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
        async Task<bool> TellAsync(string about) => await notifier.SendOnceAsync("alpha", Alpha.Dinner, "test-parent", about, new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero), new Notice("Dinner", about, "/alpha", about), Ct);
        Assert.True(await TellAsync("chicken"));
        Assert.Equal(TimeSpan.FromHours(2), Assert.Single(foyer.Pushes.Lives));

        var tidy = ActivatorUtilities.CreateInstance<SentNotificationsTidy>(foyer.Front.Services);
        await SqlAsync(foyer, "UPDATE home.notifications_sent SET sent_at = now() - interval '9 days'");
        await tidy.RoundAsync(Ct);
        Assert.False(await TellAsync("chicken"));
        await SqlAsync(foyer, "UPDATE home.notifications_sent SET sent_at = now() - interval '11 days'");
        await tidy.RoundAsync(Ct);
        Assert.Equal(0L, await SqlAsync(foyer, "SELECT count(*) FROM home.notifications_sent"));
    }

    [Fact]
    [Setting("home.search_longest"), Setting("home.sent_changes_kept"), Setting("home.saved_page_after")]
    public async Task What_a_page_sends_and_is_told()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:SearchLongest=20", "--Home:SentChangesKept=90", "--Home:SavedPageAfter=00:00:09", "--Home:OfflineForm=00:00:12");
        using var parent = await foyer.ApiAsync("parent");
        async Task<HttpStatusCode> SearchAsync(int letters) => (await parent.PostAsJsonAsync("/v1/search", new { q = new string('a', letters) }, Ct)).StatusCode;
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (await SearchAsync(20), await SearchAsync(21)));

        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Number('9000')", await alex.GetStringAsync("/sw.js", Ct), StringComparison.Ordinal);
        Assert.Contains("""{"form":12000}""", WebUtility.HtmlDecode(await alex.GetStringAsync("/", Ct)), StringComparison.Ordinal);

        await SqlAsync(foyer, "INSERT INTO home.sent_changes (id, received_at) SELECT gen_random_uuid(), now() - make_interval(days => d) FROM unnest(ARRAY[80, 91]) d");
        using var change = new HttpRequestMessage(HttpMethod.Post, "/alpha/v1/notes") { Content = JsonContent.Create("Milk"), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } };
        (await parent.SendAsync(change, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(1L, await SqlAsync(foyer, "SELECT count(*) FROM home.sent_changes WHERE received_at < now() - interval '1 day'"));
    }
}
