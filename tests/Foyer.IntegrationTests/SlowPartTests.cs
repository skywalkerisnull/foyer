using System.Text.Json;
using Foyer.StandIns;

namespace Foyer.Tests;

/// <summary>A part that's slower than a page waits for (home.part_answer): what's shown says so, never that there's nothing, and it's whole again as soon as the part answers.</summary>
public class SlowPartTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private Task<Arrangement> StartAsync(bool split, Dawdler part) => Arrangement.StartAsync(services, split, ["alpha", "epsilon"], () => [new Alpha(), part], null, "--Home:PartAnswer=1000");

    private static async Task<JsonElement> CalendarAsync(HttpClient api) => JsonDocument.Parse(await api.GetStringAsync("/v1/calendar?first_day=2026-12-21&last_day=2026-12-27", Ct)).RootElement;

    private static string[] Of(JsonElement calendar, string what) => [.. calendar.GetProperty(what).EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetProperty("title").GetString()!)];

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_calendar_says_whats_missing_and_has_it_the_next_time(bool split)
    {
        var part = new Dawdler();
        await using var foyer = await StartAsync(split, part);
        var (alex, api) = (await foyer.SignInAsync("alex"), await foyer.ApiAsync("parent"));
        part.DatesWait = Timeout.InfiniteTimeSpan;

        var without = await CalendarAsync(api);
        Assert.Equal(["epsilon"], Of(without, "unavailableParts"));
        Assert.DoesNotContain("Swimming", Of(without, "entries"));
        // The rest is there, and no day is said to be free.
        Assert.Contains("Roast chicken", Of(without, "entries"));
        Assert.Equal(7, Of(without, "unreadDays").Length);
        Assert.Contains("Epsilon isn't available just now", Said(await alex.GetStringAsync("/calendar?first=2026-12-21", Ct)), StringComparison.Ordinal);

        part.DatesWait = TimeSpan.Zero;
        var with = await CalendarAsync(api);
        Assert.Empty(Of(with, "unavailableParts"));
        Assert.Contains("Swimming", Of(with, "entries"));
        Assert.DoesNotContain("isn't available just now", Said(await alex.GetStringAsync("/calendar?first=2026-12-21", Ct)), StringComparison.Ordinal);
    }

    /// <summary>Each share of Home is asked for by itself, so a part's card may come in time and what it's waiting for not.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Home_never_says_nothing_needs_a_look_when_it_cant_know(bool split)
    {
        var part = new Dawdler();
        await using var foyer = await StartAsync(split, part);
        var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Nothing needs a look", Said(await alex.GetStringAsync("/", Ct)), StringComparison.Ordinal);

        part.LookWait = Timeout.InfiniteTimeSpan;
        var home = Said(await alex.GetStringAsync("/", Ct));
        Assert.DoesNotContain("Nothing needs a look", home, StringComparison.Ordinal);
        Assert.Contains("Some of what Epsilon has isn't here just now", home, StringComparison.Ordinal);
        // The one saved for being without a connection says so too, as it's shown again later.
        using var kept = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { { "X-Foyer-Kept", "1" } } };
        Assert.Contains("Some of what Epsilon has isn't here just now", Said(await (await alex.SendAsync(kept, Ct)).Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);

        part.LookWait = TimeSpan.Zero;
        home = Said(await alex.GetStringAsync("/", Ct));
        Assert.Contains("Nothing needs a look", home, StringComparison.Ordinal);
        Assert.DoesNotContain("isn't here just now", home, StringComparison.Ordinal);
    }

    private static string Said(string html) => System.Net.WebUtility.HtmlDecode(html);
}
