using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Persistence;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Feeding.Module.Web;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests;

/// <summary>Two containers of Feeding in front of one database: each request may go to the other one, and one may be gone half way (docs/design/homes-apart.md, step 13).</summary>
public partial class SeveralContainersTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task UntilAsync(Func<bool> so)
    {
        for (var tries = 0; !so(); tries++)
        {
            Assert.True(tries < 400, "It didn't come.");
            await Task.Delay(25, Ct);
        }
    }

    [GeneratedRegex("data-version=\"([^\"]+)\"")]
    private static partial Regex Drawn();
    private static string VersionOf(string page) => Drawn().Match(page).Groups[1].Value;

    /// <summary>A dose is never given twice on paper because its button's presses went two ways, at once or after the container that took the first has died.</summary>
    [Fact]
    public async Task A_dose_pressed_twice_is_one_whichever_container_hears_it()
    {
        await using var one = await FeedingApp.StartAsync(containers);
        await using var other = await one.BesideAsync();
        using var here = await one.ApiAsync();
        using var there = await other.ApiAsync();
        var drops = await here.PostAsync<Medicine>("medicines", new Medicine { Name = "Drops", IntervalHours = 1 });
        for (var i = 0; i < 8; i++)
        {
            var dose = new Dose { MedicineId = drops.Id, Time = Rest.Ago(10 * (i + 1)), ClientId = $"{Guid.NewGuid()}" };
            var both = await Task.WhenAll(here.PostAsync<Dose>("doses", dose), there.PostAsync<Dose>("doses", dose));
            Assert.Equal(both[0].Id, both[1].Id);
        }

        Assert.Equal(8, (await there.GetAsync<ListDosesResponse>("doses")).Doses.Count);
        var last = new Dose { MedicineId = drops.Id, Time = Rest.Ago(0.1), ClientId = $"{Guid.NewGuid()}" };
        var saved = await here.PostAsync<Dose>("doses", last);
        await one.GoAsync();
        Assert.Equal(saved.Id, (await there.PostAsync<Dose>("doses", last)).Id);
        Assert.Equal(9, (await there.GetAsync<ListDosesResponse>("doses")).Doses.Count);
        await one.ReturnAsync();
    }

    /// <summary>A page drawn by one and listening to the other has the number it's told, and is told a new one when something's recorded in either.</summary>
    [Fact]
    public async Task An_open_page_keeps_up_with_what_the_other_container_records()
    {
        await using var one = await FeedingApp.StartAsync(containers);
        await using var other = await one.BesideAsync();
        using var here = await one.ApiAsync();
        using var there = await other.ApiAsync();
        var browser = await one.SignInAsync("sam");
        await here.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(2) });
        await using var page = new HubConnectionBuilder().WithUrl(new Uri(other.Address, "feeding/hubs/live"), o => o.Headers["Authorization"] = there.DefaultRequestHeaders.Authorization!.ToString()).Build();
        var told = new ConcurrentQueue<string>();
        var from = new ConcurrentQueue<string>();
        page.On<string>("changed", told.Enqueue);
        page.On<string>("container", from.Enqueue);
        await page.StartAsync(Ct);
        await UntilAsync(() => told.Count == 1);
        // Said first. A page that had another before looks again, whatever the version.
        Assert.Equal(other.Services.GetRequiredService<Live>().Container, Assert.Single(from));
        Assert.NotEqual(one.Services.GetRequiredService<Live>().Container, from.First());
        Assert.Equal(VersionOf(await browser.PageAsync("/feeding/today")), told.Last());
        Assert.Equal(VersionOf(await browser.PageAsync(new Uri(other.Address, "feeding/today").AbsoluteUri)), told.Last());

        foreach (var api in new[] { here, there })
        {
            var (before, times) = (told.Last(), told.Count);
            await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
            await UntilAsync(() => told.Count > times);
            Assert.True(long.Parse(told.Last(), System.Globalization.CultureInfo.InvariantCulture) > long.Parse(before, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(told.Last(), VersionOf(await browser.PageAsync("/feeding/today")));
        }
    }

    /// <summary>A container that dies between saving and telling leaves open pages behind. Whoever heard nothing back sends it again, and then they're told.</summary>
    [Fact]
    public async Task What_was_saved_and_never_told_is_told_when_its_sent_again()
    {
        await using var one = await FeedingApp.StartAsync(containers);
        await using var other = await one.BesideAsync();
        using var there = await other.ApiAsync();
        var id = Guid.NewGuid();
        await using (var db = Containers.Feeding(one.Database))
        {
            using var whose = WhoseRecords.Of(1);
            db.FeedingEntries.Add(new() { DateTime = DateTime.UtcNow.AddHours(-1), IsBF = true, ClientId = id });
            await db.SaveChangesAsync(Ct);
        }

        var live = other.Services.GetRequiredService<Live>();
        var before = await live.VersionAsync(Ct);
        await there.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1), ClientId = $"{id}" });
        Assert.Single((await there.GetAsync<ListFeedsResponse>("feeds")).Feeds);
        Assert.NotEqual(before, await live.VersionAsync(Ct));
    }

    /// <summary>Each time it moves on, by however many at once, and after a backup from before is put back it doesn't come again to one a page has.</summary>
    [Fact]
    public async Task The_version_only_ever_moves_on()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var clock = new Clock();
        var contexts = app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>();
        var (one, other) = (new Live(contexts, clock), new Live(contexts, clock));
        async Task<long> NowAsync() => long.Parse(await other.VersionAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        await Task.WhenAll(one.NextAsync(), other.NextAsync());
        var first = await NowAsync();
        Assert.Equal(clock.Now.Ticks + 1, first);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => (i % 2 == 0 ? one : other).NextAsync()));
        Assert.Equal(first + 10, await NowAsync());
        await using (var db = await contexts.CreateDbContextAsync(Ct)) await db.Versions.ExecuteUpdateAsync(v => v.SetProperty(x => x.Number, 5), Ct);
        clock.Now += TimeSpan.FromMinutes(1);
        await one.NextAsync();
        Assert.Equal(clock.Now.Ticks, await NowAsync());
    }

    private static async Task<HttpResponseMessage> ChooseAsync(HttpClient browser, Uri at, string file)
    {
        using var body = new MultipartFormDataContent();
        foreach (var (name, value) in Browsing.Form(await browser.PageAsync(at.AbsoluteUri), "check").Fields) body.Add(new StringContent(value), name);
        body.Add(new StringContent(file), "file", "records.json");
        return await browser.PostAsync(at, body, Ct);
    }

    /// <summary>A file looked at by one is brought in by the other, and what was wrong with it is said by the first. The container that looked at it may have gone by then.</summary>
    [Fact]
    public async Task A_file_chosen_in_one_is_brought_in_by_the_other()
    {
        await using var one = await FeedingApp.StartAsync(containers);
        await using var other = await one.BesideAsync();
        using var there = await other.ApiAsync();
        var browser = await one.SignInAsync("sam");
        const string Records = """{"sleepSessions":[{"StartTime":"2026-12-01T10:00:00Z","EndTime":"2026-12-01T11:00:00Z"},{"StartTime":"2026-12-02T10:00:00Z","EndTime":"2026-12-02T09:00:00Z"}]}""";
        var (files, bring) = (new Uri(one.Address, "feeding/files"), new Uri(other.Address, "feeding/files/bring"));
        async Task<string> BringAsync(string shown)
        {
            using var content = new FormUrlEncodedContent(Browsing.Form(shown, "bring").Fields);
            using var answer = await browser.PostAsync(bring, content, Ct);
            Assert.Equal(HttpStatusCode.Found, answer.StatusCode);
            return answer.Headers.Location!.OriginalString;
        }

        using var looked = await ChooseAsync(browser, files, Records);
        var shown = await looked.Content.ReadAsStringAsync(Ct);
        Assert.Contains("1 to bring in", Browsing.Words(shown), StringComparison.Ordinal);
        var then = await BringAsync(shown);
        var said = Browsing.Words(await browser.PageAsync(then));
        Assert.Contains("1 brought in", said, StringComparison.Ordinal);
        Assert.Contains("weren't brought in", WebUtility.HtmlDecode(said), StringComparison.Ordinal);
        Assert.Single((await there.GetAsync<ListSleepsResponse>("sleeps?from=2026-12-01T00:00:00Z&to=2026-12-03T00:00:00Z")).Sleeps);
        // It's brought in once: the file is gone from both.
        Assert.Contains("wrong=gone", await BringAsync(shown), StringComparison.Ordinal);

        using var again = await ChooseAsync(browser, files, Records.Replace("2026-12-01", "2026-12-05", StringComparison.Ordinal));
        shown = await again.Content.ReadAsStringAsync(Ct);
        await one.GoAsync();
        Assert.Contains("added=1", await BringAsync(shown), StringComparison.Ordinal);
        await one.ReturnAsync();
    }

    /// <summary>A person's records don't stay beside the records: once its time is over a held file is deleted, whoever looks next.</summary>
    [Fact, Setting("feeding.file_held")]
    public async Task What_waits_too_long_is_deleted()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var clock = new Clock();
        var contexts = app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>();
        var held = new HeldFiles(contexts, clock);
        static ClaimsPrincipal Person(string name) => new(new ClaimsIdentity([new("sub", name), new("iss", "https://here")], "test"));
        async Task<int> LeftAsync()
        {
            await using var db = await contexts.CreateDbContextAsync(Ct);
            return await db.HeldFiles.CountAsync(Ct);
        }

        var first = await held.HoldAsync(Person("sam"), HeldFiles.File, [1], TimeSpan.FromMinutes(2));
        var next = await held.HoldAsync(Person("sam"), HeldFiles.File, [2], TimeSpan.FromMinutes(2));
        Assert.Null(await held.FindAsync(Person("sam"), HeldFiles.File, first, Ct));
        Assert.Null(await held.FindAsync(Person("alex"), HeldFiles.File, next, Ct));
        clock.Now += TimeSpan.FromSeconds(119);
        Assert.Equal([2], await held.FindAsync(Person("sam"), HeldFiles.File, next, Ct));
        Assert.Equal(1, await LeftAsync());
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(await held.FindAsync(Person("alex"), HeldFiles.Told, null, Ct));
        Assert.Equal(0, await LeftAsync());
    }

    /// <summary>Two that start at once on an empty database make one home with one set of tables, and both answer.</summary>
    [Fact]
    public async Task Two_start_at_once_on_an_empty_database()
    {
        var (one, other) = await FeedingApp.TwoAtOnceAsync(containers, await containers.EmptyDatabaseAsync());
        await using (one)
        await using (other)
        {
            using var here = await one.ApiAsync();
            using var there = await other.ApiAsync();
            var feed = await here.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
            Assert.Equal(feed.Id, Assert.Single((await there.GetAsync<ListFeedsResponse>("feeds")).Feeds).Id);
            var browser = await one.SignInAsync("sam");
            Assert.NotEmpty(VersionOf(await browser.PageAsync(new Uri(other.Address, "feeding/today").AbsoluteUri)));
        }
    }
}
