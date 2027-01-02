using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Foyer.Host.Due;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Work that's due is done once, at its time, and again when something it may go by has changed; and while nothing is, next to nothing is asked (ADR-0030).</summary>
public sealed class DueLoopTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>A piece of work that says what a test has it say.</summary>
    private sealed class Made(string part, string name, Func<Moments, CancellationToken, Task> run, bool tidy = false, bool all = false, TimeSpan rest = default) : IDueWork
    {
        public string Part => part;
        public string Name => name;
        public bool IsTidy => tidy;
        public bool OfInstallation => all;
        public TimeSpan Rest => rest;
        public Task RunAsync(Moments moments, CancellationToken ct) => run(moments, ct);
    }

    /// <summary>Only the work given, in every container.</summary>
    private static Action<IServiceCollection> Only(params IDueWork[] work) => s =>
    {
        foreach (var own in s.Where(d => d.ServiceType == typeof(IDueWork)).ToList()) s.Remove(own);
        foreach (var one in work) s.AddScoped<IDueWork>(_ => one);
    };

    private static async Task<object?> SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task UntilAsync(Func<bool> so, string what, int seconds = 20)
    {
        for (var i = 0; i < seconds * 20 && !so(); i++) await Task.Delay(50, Ct);
        Assert.True(so(), what);
    }

    private static async Task IdleAsync(Arrangement foyer)
    {
        for (var i = 0; i < 400 && (long)(await SqlAsync(foyer, "SELECT count(*) FROM home.due WHERE at <= now() OR taken_until IS NOT NULL"))! > 0; i++) await Task.Delay(50, Ct);
        Assert.Equal(0L, await SqlAsync(foyer, "SELECT count(*) FROM home.due WHERE at <= now() OR taken_until IS NOT NULL"));
    }

    private static void Ring(Arrangement foyer)
    {
        foreach (var name in new[] { "foyer", "alpha", "beta" }) foyer.Of(name).Services.GetRequiredService<DueTimes>().Ring();
    }

    [Fact]
    public async Task Of_two_containers_one_does_each_and_both_do_some()
    {
        var done = new ConcurrentBag<(int Which, string Where)>();
        // Which container it ran in, by the clock that's each one's own.
        var made = 0;
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, null, s =>
        {
            var where = "container " + Interlocked.Increment(ref made);
            Only([.. Enumerable.Range(0, 200).Select(n => new Made("home", "job-" + n, async (_, ct) =>
            {
                done.Add((n, where));
                await Task.Delay(5, ct);
            }))])(s);
        });
        // Each container that starts has all of it done, so only what comes after is counted.
        await IdleAsync(foyer);
        done.Clear();
        await SqlAsync(foyer, "UPDATE home.due SET at = now()");
        Ring(foyer);
        await UntilAsync(() => done.Count >= 200, "Not all was done.");
        await IdleAsync(foyer);
        Assert.Equal(Enumerable.Range(0, 200), done.Select(d => d.Which).Order());
        Assert.Equal(3, done.Select(d => d.Where).Distinct().Count());
    }

    [Fact]
    public async Task One_that_stopped_in_the_middle_is_made_up_for_and_one_thats_stopped_as_it_should_be_gives_it_back()
    {
        var runs = 0;
        var hang = false;
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, null, Only(new Made("home", "one", async (_, ct) =>
        {
            Interlocked.Increment(ref runs);
            if (hang) await Task.Delay(Timeout.Infinite, ct);
        })));
        await IdleAsync(foyer);
        // As one leaves it that's gone without a word: taken, for three seconds more.
        var before = runs;
        var began = Stopwatch.StartNew();
        await SqlAsync(foyer, "UPDATE home.due SET at = now(), taken_until = now() + interval '3 seconds'");
        Ring(foyer);
        await UntilAsync(() => runs > before, "Nobody took it over.");
        Assert.InRange(began.Elapsed.TotalSeconds, 2.5, 15);
        await IdleAsync(foyer);

        hang = true;
        before = runs;
        await SqlAsync(foyer, "UPDATE home.due SET at = now()");
        Ring(foyer);
        await UntilAsync(() => runs > before, "It wasn't begun.");
        hang = false;
        foreach (var name in new[] { "alpha", "beta" }) await foyer.StopOneAsync(name);
        // It was in one of the two, or is still in the third.
        if ((await SqlAsync(foyer, "SELECT taken_until IS NULL FROM home.due")) is true) await UntilAsync(() => runs > before + 1, "It wasn't given back.", 10);
    }

    /// <summary>A row says whose it is, and its work is done there and nowhere else: not where Foyer was started, and not where the one before it was. The installation's own is in no home (ADR-0028).</summary>
    [Fact]
    public async Task Each_is_done_in_the_home_its_row_names_and_the_installations_in_none()
    {
        using var nobody = TheirHome.Nobody();
        var ran = new ConcurrentQueue<(string Job, Guid? Home)>();
        Made Says(string name, bool all = false) => new("home", name, (_, _) => { ran.Enqueue((name, CurrentHome.IdOrNone)); return Task.CompletedTask; }, all: all);
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, Only(Says("one"), Says("whole", all: true)));
        await IdleAsync(foyer);
        Assert.Equal([("one", foyer.Home), ("whole", (Guid?)null)], ran.Distinct().OrderBy(r => r.Job, StringComparer.Ordinal));

        var another = Guid.CreateVersion7();
        await SqlAsync(foyer, $"INSERT INTO home.households (id, name, created_at) VALUES ('{another}', 'Another', now()); INSERT INTO home.due (id, household_id, part, job, tidy, at, turn, failures) VALUES (gen_random_uuid(), '{another}', 'home', 'one', false, now(), 0, 0)");
        ran.Clear();
        Ring(foyer);
        await UntilAsync(() => !ran.IsEmpty, "The other home's wasn't done.");
        await IdleAsync(foyer);
        Assert.Equal([("one", (Guid?)another)], ran.Distinct());

        // What's changed in one home has nothing of another's looked at.
        ran.Clear();
        using (CurrentHome.Be(another)) await foyer.Front.Services.GetRequiredService<DueTimes>().TouchAsync(null, DateTimeOffset.UtcNow, Ct);
        await UntilAsync(() => !ran.IsEmpty, "The other home's wasn't done again.");
        await IdleAsync(foyer);
        Assert.Equal([("one", (Guid?)another)], ran.Distinct());
        // Nobody's is nobody's to change.
        await Assert.ThrowsAsync<InvalidOperationException>(() => foyer.Front.Services.GetRequiredService<DueTimes>().TouchAsync(null, DateTimeOffset.UtcNow, Ct));
    }

    [Fact]
    public async Task One_that_fails_is_tried_later_and_holds_up_no_other()
    {
        var (failed, others) = (0, 0);
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, Only(
            new Made("home", "fails", (_, _) => { failed++; throw new TaskCanceledException("It gave up waiting, which isn't being told to stop"); }),
            new Made("home", "hangs", (_, ct) => Task.Delay(Timeout.Infinite, ct)),
            new Made("home", "goes", (moments, _) => { others++; moments.LookAgainAt(moments.Now.AddSeconds(1)); return Task.CompletedTask; })));
        await UntilAsync(() => others >= 3, "The others waited for it.");
        Assert.Equal(1, failed);
        Assert.Equal((1, true), (await SqlAsync(foyer, "SELECT failures FROM home.due WHERE job = 'fails'"), await SqlAsync(foyer, "SELECT at BETWEEN now() + interval '30 seconds' AND now() + interval '61 seconds' FROM home.due WHERE job = 'fails'")));
        // The second time, in two minutes.
        await SqlAsync(foyer, "UPDATE home.due SET at = now() WHERE job = 'fails'");
        await UntilAsync(() => failed == 2, "It wasn't tried again.");
        await UntilAsync(() => SqlAsync(foyer, "SELECT at > now() + interval '90 seconds' FROM home.due WHERE job = 'fails'").Result is true, "It's tried again too soon.");
    }

    /// <summary>What's changed in a part has that part's work looked at, and what's changed in Foyer everything's. Reading changes nothing, and nor does a stranger.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Whatever_is_changed_has_the_work_run_that_may_go_by_it(bool split)
    {
        var ran = new ConcurrentDictionary<string, int>();
        Made Counts(string part, string name, bool tidy = false) => new(part, name, (_, _) => { ran.AddOrUpdate(part + name, 1, (_, n) => n + 1); return Task.CompletedTask; }, tidy);
        await using var foyer = await Arrangement.StartAsync(services, split, null, null, Only(Counts("home", "a"), Counts("alpha", "b"), Counts("beta", "c"), Counts("home", "tidy", tidy: true)));
        using var alex = await foyer.ApiAsync("parent");
        // The first time anybody comes, everything's looked at.
        (await alex.GetAsync("/v1/parts", Ct)).EnsureSuccessStatusCode();
        await IdleAsync(foyer);
        async Task<string> AfterAsync(Func<Task<HttpResponseMessage>> ask)
        {
            ran.Clear();
            using var answer = await ask();
            Assert.Equal(answer.IsSuccessStatusCode, answer.StatusCode is not System.Net.HttpStatusCode.Unauthorized);
            await Task.Delay(300, Ct);
            Ring(foyer);
            await IdleAsync(foyer);
            return string.Join(' ', ran.Keys.Order(StringComparer.Ordinal));
        }

        Assert.Equal("", await AfterAsync(() => alex.GetAsync("/v1/parts", Ct)));
        Assert.Equal("alphab", await AfterAsync(() => alex.PostAsJsonAsync("/alpha/v1/notes", "Milk", Ct)));
        Assert.Equal("alphab betac homea", await AfterAsync(() => alex.PutAsJsonAsync("/v1/settings/home.clock", new { value = "24" }, Ct)));
        using var stranger = foyer.NewBrowser();
        Assert.Equal("", await AfterAsync(() => stranger.PostAsJsonAsync("/v1/search", new { q = "milk" }, Ct)));
    }

    /// <summary>What's changed while it's being done may have come too late for it, so it's done again.</summary>
    [Fact]
    public async Task Changed_while_it_runs_its_run_again()
    {
        var runs = 0;
        var (began, go) = (new SemaphoreSlim(0), new SemaphoreSlim(0));
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, Only(new Made("home", "one", async (_, ct) =>
        {
            runs++;
            began.Release();
            await go.WaitAsync(ct);
        })));
        Assert.True(await began.WaitAsync(TimeSpan.FromSeconds(20), Ct), "It wasn't run.");
        await foyer.Front.Services.GetRequiredService<DueTimes>().TouchAsync(null, DateTimeOffset.UtcNow, Ct);
        await Task.Delay(500, Ct);
        // Never two at once.
        Assert.Equal(1, runs);
        go.Release();
        Assert.True(await began.WaitAsync(TimeSpan.FromSeconds(20), Ct), "It wasn't run.");
        go.Release();
        await IdleAsync(foyer);
        Assert.Equal(2, runs);
        // Nothing said when, and nobody has used it: within the month. Once somebody has, within the hour.
        Assert.Equal(true, await SqlAsync(foyer, "SELECT at > now() + interval '29 days' FROM home.due"));
        using var alex = await foyer.ApiAsync("parent");
        (await alex.GetAsync("/v1/parts", Ct)).EnsureSuccessStatusCode();
        Assert.True(await began.WaitAsync(TimeSpan.FromSeconds(20), Ct), "It wasn't run.");
        go.Release();
        await IdleAsync(foyer);
        Assert.Equal(true, await SqlAsync(foyer, "SELECT at BETWEEN now() + interval '59 minutes' AND now() + interval '61 minutes' FROM home.due"));
    }

    /// <summary>Clearing up that ran as Foyer started, with nobody there, isn't left for the month once somebody comes back: it's for that night. Coming again doesn't put it off.</summary>
    [Fact]
    public async Task A_home_thats_used_again_is_cleared_up_that_night()
    {
        var runs = 0;
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, Only(new Made("home", "tidy", (moments, _) =>
        {
            runs++;
            moments.LookAgainTonight(TimeZoneInfo.Utc);
            return Task.CompletedTask;
        }, tidy: true)));
        await UntilAsync(() => runs == 1, "It wasn't run as Foyer started.");
        await IdleAsync(foyer);
        Assert.Equal(true, await SqlAsync(foyer, "SELECT at > now() + interval '29 days' FROM home.due"));
        using var alex = await foyer.ApiAsync("parent");
        (await alex.GetAsync("/v1/parts", Ct)).EnsureSuccessStatusCode();
        // In the small hours by the home's own clock, and not at once.
        var at = (DateTime)(await SqlAsync(foyer, "SELECT at FROM home.due"))!;
        Assert.InRange(at, DateTime.UtcNow, DateTime.UtcNow.AddHours(25));
        Assert.Equal(3, TimeZoneInfo.ConvertTimeFromUtc(at, foyer.Front.Services.GetRequiredService<IZones>().Home).Hour);
        (await alex.GetAsync("/v1/parts", Ct)).EnsureSuccessStatusCode();
        Assert.Equal((at, 1), ((DateTime)(await SqlAsync(foyer, "SELECT at FROM home.due"))!, runs));
    }

    /// <summary>One with a rest is run once for all that was changed meanwhile.</summary>
    [Fact]
    public async Task Changed_all_the_time_its_run_once_for_all_of_it_and_what_it_said_is_due_is_still_done_then()
    {
        var (runs, soon) = (new ConcurrentQueue<DateTimeOffset>(), true);
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, Only(new Made("alpha", "rests", (moments, _) =>
        {
            runs.Enqueue(DateTimeOffset.UtcNow);
            // The first time, there's something due within its rest.
            if (soon) moments.LookAgainAt(moments.Now.AddSeconds(2));
            soon = false;
            return Task.CompletedTask;
        }, rest: TimeSpan.FromSeconds(6))));
        await UntilAsync(() => runs.Count >= 2, "What it said is due wasn't done.");
        var times = runs.ToArray();
        Assert.InRange(times[1] - times[0], TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(5.5));
        for (var i = 0; i < 20; i++)
        {
            await foyer.Of("foyer").Services.GetRequiredService<DueTimes>().TouchAsync("alpha", DateTimeOffset.UtcNow, Ct);
            await Task.Delay(50, Ct);
        }

        await UntilAsync(() => runs.Count >= 3, "What was changed wasn't looked at.");
        Assert.True(runs.ToArray()[2] - times[1] >= TimeSpan.FromSeconds(5.9), "It wasn't left to rest.");
    }

    /// <summary>Foyer's own work says when there's next something to do, so it needn't look until then.</summary>
    [Fact]
    public async Task Each_of_Foyers_own_says_when_its_next_due()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        async Task<DateTimeOffset?> NextAsync(string job)
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            var moments = new Moments(DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetServices<IDueWork>().Single(w => w.Part == "home" && w.Name == job).RunAsync(moments, Ct);
            return moments.Next;
        }

        // With nothing to do, nothing says when.
        foreach (var job in new[] { "weather", "notices", "after-quiet", "calendars", "web-calendars", "memberships-over" }) Assert.Null(await NextAsync(job));

        static void In(double minutes, DateTimeOffset? next) => Assert.InRange((next!.Value - DateTimeOffset.UtcNow).TotalMinutes, minutes - 2, minutes + 2);
        var here = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        foreach (var (id, value) in new[] { ("home.quiet_from", here.AddHours(-1).ToString("HH:mm")), ("home.quiet_until", here.AddMinutes(30).ToString("HH:mm")), ("home.quiet", "true") })
            (await alex.PutAsJsonAsync("/v1/people/me/settings/" + id, new { value }, Ct)).EnsureSuccessStatusCode();
        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
            Assert.True(await notifier.SendOnceAsync("alpha", Alpha.Dinner with { ListedFor = TimeSpan.FromHours(6) }, "test-parent", "soup", DateTimeOffset.UtcNow, new("soup", "", "/alpha/plan", "soup"), Ct));
        }

        // Somebody who leaves is seen to as their last day ends, by the home's clock.
        await SqlAsync(foyer, "UPDATE home.memberships SET ends_on = (now() AT TIME ZONE 'Australia/Brisbane')::date + 2");
        In((here.Date.AddDays(3) - here.DateTime).TotalMinutes, await NextAsync("memberships-over"));
        await SqlAsync(foyer, "UPDATE home.memberships SET ends_on = NULL");

        In(30, await NextAsync("after-quiet"));
        In(360, await NextAsync("notices"));
        // And the loop has heard of it, without anybody having said so.
        await IdleAsync(foyer);
        Assert.Equal(true, await SqlAsync(foyer, "SELECT at BETWEEN now() + interval '28 minutes' AND now() + interval '32 minutes' FROM home.due WHERE job = 'after-quiet'"));

        await SqlAsync(foyer, "UPDATE home.notices SET until = now() + interval '3 minutes'");
        In(3, await NextAsync("notices"));
        await SqlAsync(foyer, "UPDATE home.notices SET until = now() - interval '3 minutes'");
        Assert.Null(await NextAsync("notices"));
        Assert.Equal(0L, await SqlAsync(foyer, "SELECT count(*) FROM home.notices"));

        // Whoever says where home is has its weather fetched at once, by the loop, and then when it's next to be.
        (await alex.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.0512, longitude = 150.0444, town = "Mallee Hollow", elevationM = 412 }, Ct)).EnsureSuccessStatusCode();
        await UntilAsync(() => SqlAsync(foyer, "SELECT last_ok_at IS NOT NULL AND next_fetch_at > now() FROM home.weather_place").Result is true, "The weather wasn't fetched.");
        var minutes = Convert.ToDouble(await SqlAsync(foyer, "SELECT (extract(epoch FROM next_fetch_at - now()) / 60)::float8 FROM home.weather_place"), System.Globalization.CultureInfo.InvariantCulture);
        In(minutes, await NextAsync("weather"));
    }

    /// <summary>However many homes there are, it's one question each half minute while nothing is due in any.</summary>
    [Fact]
    public async Task Five_hundred_homes_asleep_cost_no_more_than_one()
    {
        var runs = 0;
        // Three hundred times as fast: an hour is twelve seconds.
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, null, s =>
        {
            Only(new Made("home", "one", (_, _) => { Interlocked.Increment(ref runs); return Task.CompletedTask; }))(s);
            s.AddSingleton<TimeProvider>(new AtRestTests.Fast(300));
        });
        await SqlAsync(foyer, """
            INSERT INTO home.households (id, name, created_at) SELECT gen_random_uuid(), 'Home ' || n, now() FROM generate_series(1, 499) n;
            INSERT INTO home.due (id, household_id, part, job, tidy, at, turn, failures) SELECT gen_random_uuid(), h.id, 'home', 'one', false, now(), 0, 0 FROM home.households h ON CONFLICT DO NOTHING;
            """);
        foyer.Front.Services.GetRequiredService<DueTimes>().Ring();
        await UntilAsync(() => runs >= 500, "Not every home's was done.", 60);
        await Task.Delay(1000, Ct);
        runs = 0;
        using var asked = new Asked(foyer.Database);
        await Task.Delay(TimeSpan.FromSeconds(12), Ct);
        Assert.Equal(0, runs);
        Assert.InRange(asked.All.Count(s => s.Contains("home.due", StringComparison.Ordinal)), 10, 150);
    }
}
