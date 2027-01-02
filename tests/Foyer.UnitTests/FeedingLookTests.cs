using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Module;
using Feeding.Module.Auth;
using Feeding.Module.Web;
using Feeding.Module.Web.Pages;
using Foyer.Tests;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foyer.UnitTests;

/// <summary>Feeding's Today and timeline as the server draws them from what the API says: here, and not with Feeding's own, as those all start its database. It's 19:30 on Friday 3 July 2026 in Sydney.</summary>
public sealed class FeedingLookTests
{
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static readonly DateTimeOffset Now = new(2026, 7, 3, 9, 30, 0, TimeSpan.Zero);

    private static Timestamp At(string utc) => Timestamp.FromDateTimeOffset(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));

    private static TimelineEntry Entry(EntryKind kind, int id, string utc, string title, string detail = "") => new() { Kind = kind, Id = id, Time = At(utc), Title = title, Detail = detail, CreateTime = At("2026-06-01T00:00Z") };
    private static TimelineEntry Food(int id, string utc, MealOfDay meal, string name) => Entry(EntryKind.Solids, id, utc, $"{meal} · {name}").Of(e => e.MealOfDay = meal);
    private static TimelineEntry Meal(int id, string utc, MealOfDay meal, string name) => Entry(EntryKind.Meal, id, utc, name, "2 foods").Of(e => e.MealOfDay = meal);
    private static TimelineEntry Slept(int id, string from, string to) => Entry(EntryKind.Sleep, id, to, "Sleep", "from – to").Of(e => e.StartTime = At(from));

    [Fact]
    public async Task Recent_activity_has_one_row_for_what_was_eaten_at_once_and_all_of_a_row_opens_it()
    {
        TimelineEntry[] entries =
        [
            Entry(EntryKind.Nappy, 1, "2026-07-03T08:00Z", "Dirty M · Wet M").Of(e => e.CreateTime = Timestamp.FromDateTimeOffset(Now.AddSeconds(-2))),
            Food(2, "2026-07-03T07:30Z", MealOfDay.Dinner, "Pear"), Meal(3, "2026-07-03T07:30Z", MealOfDay.Dinner, "Fish pie"), Food(4, "2026-07-03T07:30Z", MealOfDay.Dinner, "Peas"),
            Meal(5, "2026-07-03T02:00Z", MealOfDay.Lunch, "Soup"),
            Entry(EntryKind.Feed, 6, "2026-07-02T09:00Z", "Formula", "120 mL F"),
            // Over 72 hours ago.
            Entry(EntryKind.Feed, 7, "2026-06-30T09:00Z", "Breastfeed", "9m"),
        ];
        var recent = Recent(await DrawAsync<Today>("/feeding/today", entries));
        Assert.Equal(["nappy-1", "meal-3", "meal-5", "feed-6"], Entries(recent));
        Assert.Matches("17:30 Dinner · Fish pie, Pear, Peas 12:00 Lunch · Soup 2 foods Yesterday 19:00 Formula 120 mL F$", Words(recent));
        Assert.Matches("18:00 Dirty M · Wet M Just now Wet, Dirty", Words(recent));
        Assert.Contains("href=\"/feeding/timeline\">Full timeline</a>", recent);
        foreach (var to in (string[])["/feeding/timeline/nappy/1?back=today", "/feeding/solids/sitting/meal-3?back=today", "/feeding/timeline/feed/6?back=today"]) Assert.Contains($"<a class=\"over-row\" href=\"{to}\">", recent);
        Assert.Equal(4, Regex.Count(recent, "#i-right"));

        // For someone who may only look, nothing is a link, nor looks like one.
        var looking = Recent(await DrawAsync<Today>("/feeding/today", entries, may: false));
        Assert.Equal(4, Entries(looking).Length);
        Assert.DoesNotContain("over-row", looking);
        Assert.DoesNotContain("#i-right", looking);
        Assert.Contains("Nothing in the last 3 days. What's logged is listed here.", Words(Recent(await DrawAsync<Today>("/feeding/today", []))));
    }

    /// <summary>After a time away a blank list looks as if everything had been lost.</summary>
    [Fact]
    public async Task With_nothing_lately_what_was_before_it_is_listed()
    {
        TimelineEntry[] entries = [Entry(EntryKind.Feed, 7, "2026-06-20T09:00Z", "Breastfeed", "9m"), Entry(EntryKind.Nappy, 8, "2026-06-19T01:00Z", "Wet M")];
        var recent = Recent(await DrawAsync<Today>("/feeding/today", entries, today: new() { LastFeed = new() { Id = 7, Time = At("2026-06-20T09:00Z") } }));
        Assert.Equal(["feed-7", "nappy-8"], Entries(recent));
        Assert.Contains("Nothing in the last 3 days. The latest before that:", Words(recent));
    }

    /// <summary>In the list a row says the same as on Today, food by food as each can be put back by itself.</summary>
    [Fact]
    public async Task The_list_has_the_same_rows()
    {
        var list = await DrawAsync<Timeline>("/feeding/timeline?view=list", [Food(2, "2026-07-03T07:30Z", MealOfDay.Dinner, "Pear"), Meal(3, "2026-07-03T07:30Z", MealOfDay.Dinner, "Fish pie"), Slept(4, "2026-07-03T06:00Z", "2026-07-03T06:00Z").Of(e => e.UnderWay = true)]);
        Assert.Equal(["solids-2", "meal-3", "sleep-4"], Entries(list));
        Assert.Contains("17:30 Dinner · Pear 17:30 Dinner · Fish pie 2 foods Now Sleep Still asleep", Words(list));
    }

    /// <summary>What a day says was slept is what's drawn for it. It said a night whole, on the day it ended.</summary>
    [Theory, InlineData("list"), InlineData("ribbon"), InlineData("lanes")]
    public async Task A_days_sleep_is_what_fell_in_it(string view)
    {
        // 19:00 to 06:00, and a nap from 12:00 to 13:30 that someone else put down as 13:00 to 14:00.
        var page = await DrawAsync<Timeline>($"/feeding/timeline?view={view}", [Slept(1, "2026-07-01T09:00Z", "2026-07-01T20:00Z"), Slept(2, "2026-07-02T02:00Z", "2026-07-02T03:30Z"), Slept(3, "2026-07-02T03:00Z", "2026-07-02T04:00Z")]);
        string Of(string day) => Words(Regex.Match(page, $"<section data-day=\"{day}\".*?</section>", RegexOptions.Singleline).Value);
        Assert.Contains("0 feeds, 0 nappies, 5h sleep", Of("2026-07-01"));
        Assert.Contains("0 feeds, 0 nappies, 8h sleep", Of("2026-07-02"));
    }

    /// <summary>Over the nights the clocks change there, 4 October and 5 April.</summary>
    [Theory]
    [InlineData("2026-10-04", "2026-10-03T13:00Z", "2026-10-03T19:00Z", 5 * 60)]
    [InlineData("2026-10-04", "2026-10-03T14:00Z", "2026-10-04T13:00Z", 23 * 60)]
    [InlineData("2026-04-05", "2026-04-04T12:00Z", "2026-04-04T19:00Z", 6 * 60)]
    [InlineData("2026-04-05", "2026-04-04T15:30Z", "2026-04-04T16:10Z", 40)]
    [InlineData("2026-04-04", "2026-04-04T12:00Z", "2026-04-04T19:00Z", 60)]
    // Longer than a day, one of its times is wrong.
    [InlineData("2026-07-02", "2026-07-01T10:00Z", "2026-07-02T10:01Z", 0)]
    public void Sleep_is_counted_by_the_time_that_passed(string day, string from, string to, int minutes) =>
        Assert.Equal(minutes, Sleeps.SleptOn(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), Sydney, [(At(from).ToDateTime(), At(to).ToDateTime())]));

    /// <summary>Every mark is named, and leads to what it is, whatever it looks like.</summary>
    [Fact]
    public async Task The_ribbon_names_each_mark_and_explains_it_once()
    {
        var page = await DrawAsync<Timeline>("/feeding/timeline?view=ribbon", [Entry(EntryKind.Feed, 1, "2026-07-03T00:00Z", "Formula", "120 mL F"), Food(2, "2026-07-03T02:00Z", MealOfDay.Lunch, "Pear"), Meal(3, "2026-07-03T07:30Z", MealOfDay.Dinner, "Fish pie"), Slept(4, "2026-07-02T09:00Z", "2026-07-02T20:00Z")]);
        Assert.Matches("<a class=\"mk k-feed\" href=\"/feeding/timeline/feed/1\\?view=ribbon\"[^>]*title=\"Formula, 120 mL F, 10:00\" aria-label=\"Formula, 120 mL F, 10:00\"", WebUtility.HtmlDecode(page));
        Assert.Matches("title=\"Dinner · Fish pie, 2 foods, 17:30\"", WebUtility.HtmlDecode(page));
        Assert.Equal("Sleep Feeds Solids", Words(Assert.Single(Regex.Matches(page, "<p class=\"key\".*?</p>", RegexOptions.Singleline)).Value));
        Assert.Single(Regex.Matches(page, "<i class=\"now\""));
    }

    private static string Recent(string page) => Regex.Match(page, "<section>(?:(?!<section).)*Recent activity</h2>.*?</section>", RegexOptions.Singleline).Value;
    private static string[] Entries(string html) => [.. Regex.Matches(html, "data-entry=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
    private static string Words(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), "\\s+", " ").Trim();

    internal static async Task<string> DrawAsync<TPage>(string address, IReadOnlyList<TimelineEntry> entries, bool may = true, GetTodayResponse? today = null, ISettings? settings = null) where TPage : IComponent
    {
        var (path, query) = address.Split('?') is [var p, var q] ? (p, "?" + q) : (address, "");
        var http = new DefaultHttpContext { Request = { Method = "GET", Path = path, QueryString = new(query) }, User = new(new ClaimsIdentity[] { new([], "test"), new Allowed(may ? new HashSet<string> { FeedingPolicies.Log } : []) }) };
        var accessor = new HttpContextAccessor { HttpContext = http };
        using var home = CurrentHome.Be(Guid.NewGuid());
        using var api = new HttpClient(new Answers(entries, today ?? new())) { BaseAddress = new("http://foyer.example/") };
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).AddSingleton<ISettings>(settings ?? new Chosen()).AddSingleton<IHttpContextAccessor>(accessor)
            .AddSingleton<IFeatures, AllOn>().AddSingleton<IZones, InSydney>().AddSingleton<TimeProvider, Stopped>().AddSingleton<Ways>().AddSingleton<Household>().AddSingleton(new HomeMemory(TimeProvider.System, () => 1 << 20, () => TimeSpan.FromMinutes(15))).AddSingleton<Live>().AddSingleton<Rights>().AddSingleton<CurrentBaby>().AddSingleton<Uses>()
            .AddSingleton(s => new LumenSettings(s.GetRequiredService<IConfiguration>())).AddSingleton(s => new FeedingClient(api, s.GetRequiredService<CurrentBaby>()));
        services.AddCascadingValue(_ => (HttpContext)http);
        services.AddCascadingValue(_ => Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(http.User)));
        services.AddSingleton<ILumenThere, Offered>();
        services.AddSupplyValueFromQueryProvider();
        services.AddSingleton<NavigationManager, Here>();
        await using var all = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(all, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<TPage>()).ToHtmlString());
    }

    /// <summary>What was recorded, and of anything else that there's nothing.</summary>
    private sealed class Answers(IReadOnlyList<TimelineEntry> entries, GetTodayResponse today) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            IMessage said = request.RequestUri!.AbsolutePath switch
            {
                "/feeding/v1/babies" => new ListBabiesResponse { Babies = { new Baby { Id = 1, Name = "Wren" } } },
                "/feeding/v1/today" => today,
                "/feeding/v1/timeline" => new ListTimelineResponse { Entries = { entries } },
                _ => new Empty(),
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(JsonFormatter.Default.Format(said)) });
        }
    }

    private sealed class Here : NavigationManager
    {
        public Here() => Initialize("http://foyer.example/", "http://foyer.example/");
    }

    private sealed class Stopped : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllOn : IFeatures
    {
        public bool On(string feature) => feature != Switches.Camera;
        public bool On(string feature, string subject) => On(feature);
    }

    private sealed class Offered : ILumenThere
    {
        public Task<bool> ShowsAsync(string part, ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class InSydney : IZones
    {
        public TimeZoneInfo Home => Sydney;
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Sydney);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Sydney);
    }
}

file static class Entries
{
    public static TimelineEntry Of(this TimelineEntry entry, Action<TimelineEntry> with)
    {
        with(entry);
        return entry;
    }
}
