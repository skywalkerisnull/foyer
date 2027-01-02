using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foyer.IntegrationTests;

/// <summary>A part says something is due, from wherever it runs, and the right phones hear it once.</summary>
public class NotificationTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private static async Task<string> SignUpAsync(HttpClient who)
    {
        var endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N");
        using var answer = await who.PostAsJsonAsync("/v1/push-devices", new { endpoint, p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)) }, Ct);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Ct));
        return endpoint;
    }

    private static async Task<string[]> KindsAsync(HttpClient who) =>
        [.. (await who.GetFromJsonAsync<JsonNode>("/v1/notification-preferences", Ct))!["kinds"]?.AsArray().Select(k => k!["kind"]!.GetValue<string>()) ?? []];

    /// <summary>As the part's own background work would: tells everyone listening.</summary>
    private static async Task<int> TellAsync(Arrangement foyer, string part, NotificationKind kind, string about, DateTimeOffset due, CancellationToken? until = null)
    {
        var ct = until ?? Ct;
        await using var scope = foyer.Of(part).Services.CreateAsyncScope();
        var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
        var sent = 0;
        foreach (var to in await notifier.ListenersAsync(part, kind, ct))
        {
            if (await notifier.SendOnceAsync(part, kind, to.Subject, about, due, new Notice(kind.Title, about, "/" + part, about), ct)) sent++;
        }

        return sent;
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task What_a_part_says_goes_once_to_those_who_can_open_it(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var (adults, childs) = (await SignUpAsync(adult), await SignUpAsync(child));

        // A child isn't told there's a part for adults only, not even by what it would say.
        Assert.Equal(["alpha.dinner", "beta.bill", "home.page_sent", "home.assistant_asks"], await KindsAsync(adult));
        Assert.Equal(["alpha.dinner", "home.page_sent", "home.assistant_asks"], await KindsAsync(child));
        Assert.Equal(HttpStatusCode.BadRequest, (await child.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "beta.bill", enabled = true } } }, Ct)).StatusCode);

        var due = new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero);
        Assert.Equal(2, await TellAsync(foyer, "alpha", Alpha.Dinner, "chicken", due));
        Assert.Equal(1, await TellAsync(foyer, "beta", Beta.Bill, "power", due));
        Assert.Equal([adults], foyer.Pushes.Sent.Where(s => s.Notice.Body == "power").Select(s => s.Endpoint));

        // Worked out again, it isn't said again; due at another time, it is.
        Assert.Equal(0, await TellAsync(foyer, "alpha", Alpha.Dinner, "chicken", due));
        Assert.Equal(2, await TellAsync(foyer, "alpha", Alpha.Dinner, "chicken", due.AddDays(1)));

        // Someone who turned it off hears nothing on their phone, and has it on their list.
        (await child.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "alpha.dinner", enabled = false } } }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(2, await TellAsync(foyer, "alpha", Alpha.Dinner, "soup", due));
        Assert.DoesNotContain(foyer.Pushes.Sent, s => s.Endpoint == childs && s.Notice.Body == "soup");
        Assert.Contains("soup", await child.GetStringAsync("/v1/attention", Ct), StringComparison.Ordinal);

        // Turned off, a part says nothing and its choices leave the page. Back on, they're as they were.
        (await adult.PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal(0, await TellAsync(foyer, "alpha", Alpha.Dinner, "pie", due));
        Assert.Equal(["beta.bill", "home.page_sent", "home.assistant_asks"], await KindsAsync(adult));
        (await adult.PutAsJsonAsync("/v1/parts/alpha", new { on = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        // The child's is on their list again, and still not on their phone.
        Assert.Equal(2, await TellAsync(foyer, "alpha", Alpha.Dinner, "pie", due));
        Assert.Equal([adults], foyer.Pushes.Sent.Where(s => s.Notice.Body == "pie").Select(s => s.Endpoint));
    }

    /// <summary>Containers that work it out at the same moment: one of them says it. The same on the list, and for what's only for phones.</summary>
    [Fact]
    public async Task Said_by_many_at_once_it_goes_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        await SignUpAsync(adult);
        var due = new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero);
        foreach (var kind in new[] { Alpha.Dinner, Alpha.Dinner with { ListedFor = TimeSpan.Zero } })
        {
            var about = kind.Listed > TimeSpan.Zero ? "listed" : "phone";
            Assert.Equal(1, (await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => TellAsync(foyer, "alpha", kind, about, due)))).Sum());
            Assert.Single(foyer.Pushes.Sent, s => s.Notice.Body == about);
        }
    }

    /// <summary>Claimed, and the container stops before a push service has it. Started again, the part works it out again as it always does, and it's sent. The same on the list, and for what's only for phones.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Claimed_and_then_stopped_its_sent_by_the_next(bool listed)
    {
        var pushes = new CutOff();
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, null, s => s.AddSingleton<IPushTransport>(pushes), "--Home:PushWait=00:00:02");
        using var adult = await foyer.ApiAsync("parent");
        await SignUpAsync(adult);
        var (due, kind) = (new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero), listed ? Alpha.Dinner : Alpha.Dinner with { ListedFor = TimeSpan.Zero });

        pushes.Hang = true;
        var telling = TellAsync(foyer, "alpha", kind, "chicken", due, foyer.Of("alpha").Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        await pushes.Asked.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        await foyer.StopOneAsync("alpha");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => telling);
        Assert.Empty(pushes.Sent);

        pushes.Hang = false;
        await foyer.StartOneAsync("alpha");
        // Asked at once: a part that writes down that it's been told isn't to do so while it hasn't.
        Assert.Equal(1, await TellAsync(foyer, "alpha", kind, "chicken", due));
        Assert.Equal("chicken", Assert.Single(pushes.Sent).Body);
        Assert.Equal(0, await TellAsync(foyer, "alpha", kind, "chicken", due));
        Assert.Single(pushes.Sent);
    }

    /// <summary>What's owed to a phone isn't sent any more once it's been dealt with, turned off or replaced.</summary>
    [Fact]
    public async Task Whats_owed_goes_by_how_things_stand_when_its_sent()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        await SignUpAsync(adult);
        var due = new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero);
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        // As one that stopped an hour ago leaves it.
        async Task<int> OweAsync(string about)
        {
            await using var owe = data.CreateCommand("UPDATE home.notifications_sent SET push_since = now() - interval '1 hour' WHERE about = $1");
            owe.Parameters.AddWithValue(about);
            return await owe.ExecuteNonQueryAsync(Ct);
        }

        async Task<string> KeyOfAsync(string title) => (await adult.GetFromJsonAsync<JsonNode>("/v1/attention", Ct))!["items"]!.AsArray().Single(i => i!["detail"]!.GetValue<string>() == title)!["key"]!.GetValue<string>();
        foreach (var verb in new[] { "open", "clear" })
        {
            Assert.Equal(1, await TellAsync(foyer, "alpha", Alpha.Dinner, verb, due));
            Assert.Equal(1, await OweAsync(verb));
            var key = await KeyOfAsync(verb);
            (await adult.PostAsJsonAsync("/v1/attention:" + verb, verb == "open" ? new { key } : new { keys = new[] { key } } as object, Ct)).EnsureSuccessStatusCode();
            Assert.Equal(0, await TellAsync(foyer, "alpha", Alpha.Dinner, verb, due));
        }

        await TellAsync(foyer, "alpha", Alpha.Dinner, "off", due);
        await OweAsync("off");
        (await adult.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "alpha.dinner", enabled = false } } }, Ct)).EnsureSuccessStatusCode();
        await TellAsync(foyer, "alpha", Alpha.Dinner, "off", due);
        (await adult.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "alpha.dinner", enabled = true } } }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(0, await TellAsync(foyer, "alpha", Alpha.Dinner, "off", due));
        Assert.Equal(["open", "clear", "off"], foyer.Pushes.Sent.Select(s => s.Notice.Body));

        // Two that both find it owed: one of them sends it.
        await TellAsync(foyer, "alpha", Alpha.Dinner, "both", due);
        await OweAsync("both");
        Assert.Equal(1, (await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => TellAsync(foyer, "alpha", Alpha.Dinner, "both", due)))).Sum());
        Assert.Equal(2, foyer.Pushes.Sent.Count(s => s.Notice.Body == "both"));
    }

    /// <summary>A push service that doesn't answer while it's told to hang, until the container stops.</summary>
    internal sealed class CutOff : IPushTransport
    {
        public volatile bool Hang;
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public System.Collections.Concurrent.ConcurrentQueue<Notice> Sent { get; } = new();

        public async Task<PushOutcome> SendAsync(PushDeviceEntity device, Notice notice, ModuleInfo? from, string? key, TimeSpan timeToLive, bool urgent, CancellationToken ct)
        {
            if (Hang)
            {
                Asked.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }

            Sent.Enqueue(notice);
            return PushOutcome.Delivered;
        }
    }

    /// <summary>A part only those let in may open says nothing to anyone else, an adult nobody has said a word about among them.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public async Task A_closed_part_tells_only_those_let_in(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var (adults, childs) = (await SignUpAsync(adult), await SignUpAsync(child));
        var robin = (await child.GetFromJsonAsync<JsonNode>("/v1/people/me/access", Ct))!["personId"]!.GetValue<string>();
        (await adult.PutAsJsonAsync("/v1/parts/beta", new { letInOnly = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var due = new DateTimeOffset(2026, 12, 27, 7, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, await TellAsync(foyer, "beta", Beta.Bill, "power", due));

        (await adult.PatchAsJsonAsync($"/v1/people/{robin}/access", new { changes = new Dictionary<string, bool> { ["beta"] = true } }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(2, await TellAsync(foyer, "beta", Beta.Bill, "water", due));
        Assert.Contains("beta.bill", await KindsAsync(child));

        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var forget = data.CreateCommand("DELETE FROM home.person_access WHERE what = 'beta'");
        await forget.ExecuteNonQueryAsync(Ct);
        await Arrangement.SettleAsync();
        Assert.Equal(0, await TellAsync(foyer, "beta", Beta.Bill, "gas", due));
        Assert.DoesNotContain("beta.bill", await KindsAsync(adult));
        Assert.Equal([adults], foyer.Pushes.Sent.Where(s => s.Notice.Body == "power").Select(s => s.Endpoint));
        Assert.Contains(foyer.Pushes.Sent, s => s.Endpoint == childs && s.Notice.Body == "water");
    }

    [Fact]
    public async Task The_page_shows_each_part_and_its_switches()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");

        var adults = await alex.GetStringAsync("/notifications", Ct);
        Assert.Contains("Dinner is ready", adults);
        Assert.Contains("A bill is due", adults);
        Assert.Contains("name=\"time:alpha.dinner\" value=\"17:00\"", adults);
        var childs = await robin.GetStringAsync("/notifications", Ct);
        Assert.Contains("Dinner is ready", childs);
        Assert.DoesNotContain("A bill is due", childs);
        Assert.DoesNotContain("Beta", childs);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public async Task Every_request_is_traced_to_its_part_and_says_nothing_of_what_was_asked(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var alex = await foyer.SignInAsync("alex");
        var seen = new System.Collections.Concurrent.ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Microsoft.AspNetCore", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded, ActivityStopped = seen.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        // The listener hears every server in this process, other tests' too, so only what carries this test's own trace is looked at.
        using var mine = new Activity("test").Start();
        var mark = "words" + Guid.NewGuid().ToString("N");
        (await alex.GetAsync("/alpha/plan?q=" + mark, Ct)).EnsureSuccessStatusCode();
        (await alex.GetAsync("/", Ct)).EnsureSuccessStatusCode();
        await Task.Delay(200, Ct);

        string?[] Parts(string path) => [.. seen.Where(a => a.TraceId == mine.TraceId).Where(a => a.GetTagItem("url.path") as string == path).Select(a => a.GetTagItem(Telemetry.PartTag) as string).Distinct()];
        Assert.Equal(["alpha"], Parts("/alpha/plan"));
        Assert.Equal(["home"], Parts("/"));
        Assert.DoesNotContain(seen.SelectMany(a => a.TagObjects), t => t.Value?.ToString()?.Contains(mark, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Someone_who_loses_their_role_hears_nothing_more()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        await using (var scope = foyer.Of("alpha").Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Foyer.Host.Data.HomeDbContext>();
            var person = new Foyer.Host.Data.PersonEntity { Id = Guid.NewGuid(), Name = "Robin", NameKey = "robin", Role = 1, Colour = 1, Subject = "norole-robin", SignedInAsAdult = true };
            db.PersonAccess.Add(new() { PersonId = person.Id, What = "beta", Allowed = true });
            db.People.Add(person);
            db.PushDevices.Add(new() { Id = Guid.NewGuid(), PersonId = person.Id, IsAdult = true, Endpoint = "https://web.push.apple.com/robin", P256dh = "x", Auth = "x" });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(1, await TellAsync(foyer, "alpha", Alpha.Dinner, "before", DateTimeOffset.UtcNow));
        Assert.Equal(1, await TellAsync(foyer, "beta", Beta.Bill, "before", DateTimeOffset.UtcNow.AddMinutes(-1)));
        await foyer.SignInAsync("norole-robin");
        Assert.Equal(0, await TellAsync(foyer, "alpha", Alpha.Dinner, "after", DateTimeOffset.UtcNow));
        Assert.Equal(0, await TellAsync(foyer, "beta", Beta.Bill, "after", DateTimeOffset.UtcNow));
        Assert.Equal(["before", "before"], foyer.Pushes.Sent.Select(p => p.Notice.Body));
        // Nor is anything kept of what they were told, or of their being let in: back one day, someone says so again.
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var left = data.CreateCommand("SELECT (SELECT count(*) FROM home.notices) + (SELECT count(*) FROM home.person_access) + (SELECT count(*) FROM home.people WHERE signed_in_as_adult IS NOT NULL)");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }
}
