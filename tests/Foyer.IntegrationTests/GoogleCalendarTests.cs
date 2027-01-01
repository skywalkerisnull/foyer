using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foyer.Host.Calendar;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>Google Calendar, connected as Microsoft 365 is (ADR-0009, ADR-0010). <see cref="Outside"/> stands in for Google.</summary>
public sealed class GoogleCalendarTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static readonly DateOnly Sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14 - (int)DateTime.UtcNow.DayOfWeek);
    private static string Day(int after) => Sunday.AddDays(after).ToString("yyyy-MM-dd");
    private const string Club = "club123@group.calendar.google.com";

    private const string Lists = $$"""
        {"items":[{"id":"alex@example.com","summary":"alex@example.com","primary":true,"accessRole":"owner"},
        {"id":"{{Club}}","summary":"Club","accessRole":"owner","dataOwner":"alex@example.com"},
        {"id":"blair@example.com","summary":"Blair","accessRole":"owner"},
        {"id":"shared456@group.calendar.google.com","summary":"Theirs","accessRole":"owner","dataOwner":"blair@example.com"},
        {"id":"holidays@group.v.calendar.google.com","summary":"Holidays","accessRole":"reader"}]}
        """;

    private static string Timed(string subject, string start, string end, string more = "") =>
        $$"""{"status":"confirmed","summary":"{{subject}}","location":"Somewhere","start":{"dateTime":"{{start}}+10:00"},"end":{"dateTime":"{{end}}+10:00"}{{more}}}""";

    private static string AllDay(string subject, string start, string end, string more = "") => $$"""{"status":"confirmed","summary":"{{subject}}","start":{"date":"{{start}}"},"end":{"date":"{{end}}"}{{more}}}""";

    private static void Fill(Outside outside)
    {
        // A series, each time by itself: one moved to the afternoon, one cancelled.
        outside.Google.Add(("pageToken=two", $$"""{"items":[{{AllDay("Camping", Day(3), Day(5))}}]}"""));
        outside.Google.Add(($"calendars/alex@example.com/events", $$"""{"items":[{{string.Join(',',
            Timed("Swimming", $"{Day(0)}T09:00:00", $"{Day(0)}T10:00:00"),
            Timed("Swimming", $"{Day(1)}T15:00:00", $"{Day(1)}T16:00:00", ",\"recurringEventId\":\"swim\""),
            """{"status":"cancelled","recurringEventId":"swim"}""",
            AllDay("Birthday", Day(2), Day(3), ",\"transparency\":\"transparent\""),
            Timed("Surprise", $"{Day(2)}T11:00:00", $"{Day(2)}T12:00:00", ",\"visibility\":\"private\""),
            Timed("Not going", $"{Day(2)}T13:00:00", $"{Day(2)}T14:00:00", ",\"attendees\":[{\"self\":true,\"responseStatus\":\"declined\"}]"))}}],"nextPageToken":"two"}"""));
        outside.Google.Add(($"calendars/{Club}/events", """{"items":[]}"""));
        outside.Google.Add(("calendarList?", Lists));
    }

    /// <summary>To Google and back, as a browser goes: what Google is asked for is looked at, and its answer is brought back by hand.</summary>
    private static async Task<string> AgreeAsync(HttpClient browser)
    {
        var sent = await ConnectionTests.PostAsync(browser, "/connections/google");
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        var there = sent.Headers.Location!;
        Assert.Equal("accounts.google.com", there.Host);
        var asked = QueryHelpers.ParseQuery(there.Query);
        Assert.Equal(("offline", "S256", "code"), (asked["access_type"].ToString(), asked["code_challenge_method"].ToString(), asked["response_type"].ToString()));
        Assert.Contains("consent", asked["prompt"].ToString());
        Assert.Equal("https://www.googleapis.com/auth/calendar.calendarlist.readonly https://www.googleapis.com/auth/calendar.events.owned.readonly", asked["scope"].ToString());
        return $"/connections/google/callback?code=made-up&state={Uri.EscapeDataString(asked["state"].ToString())}";
    }

    private static async Task<string> BackAsync(HttpClient browser, string to) => Uri.UnescapeDataString((await browser.GetAsync(to, Ct)).Headers.Location!.OriginalString);

    private static async Task<HttpClient> ConnectAsync(Arrangement foyer, string name = "alex")
    {
        var browser = await foyer.SignInAsync(name);
        Assert.Contains("done=connected", await BackAsync(browser, await AgreeAsync(browser)));
        return browser;
    }

    private static Task<Arrangement> StartAsync(Services services, bool split = false) => Arrangement.StartAsync(services, split, null, Arrangement.WithGoogle);

    /// <summary>What someone's own Connections page says of their Google. A connection is its owner's: an API client here is another person, who has none.</summary>
    private static async Task<string> GoogleAsync(HttpClient browser) =>
        System.Text.RegularExpressions.Regex.Match(await browser.GetStringAsync("/connections", Ct), "<section aria-labelledby=\"google\".*?</section>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;

    private static async Task<JsonElement> OnAsync(HttpClient http) => await http.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={Day(0)}&last_day={Day(6)}", Ct);
    private static List<string> Titles(JsonElement on) => [.. on.GetProperty("entries").EnumerateArray().Where(e => !e.TryGetProperty("part", out var p) || p.GetString() is "")
        .Select(e => $"{DateOnly.Parse(e.GetProperty("firstDay").GetString()!).DayNumber - Sunday.DayNumber}:{(e.TryGetProperty("title", out var t) ? t.GetString() : "")}")];

    private static async Task ShareAsync(HttpClient browser, string calendar, int sharing)
    {
        var page = await browser.GetStringAsync("/calendar/calendars", Ct);
        var id = System.Text.RegularExpressions.Regex.Match(page, "id=\"c-([^\"]+)\">" + calendar + "<").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await ConnectionTests.PostAsync(browser, "/calendar/sharing", ("id", id), ("sharing", $"{sharing}"))).StatusCode);
    }

    private static async Task<bool> ReadAsync(Arrangement foyer)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var whose = data.CreateCommand("SELECT person_id FROM home.connections LIMIT 1");
        return await scope.ServiceProvider.GetRequiredService<CalendarReader>().ReadAsync((Guid)(await whose.ExecuteScalarAsync(Ct))!, Ct);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Connected_their_own_calendars_show_as_busy_until_they_share_more(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        var code = foyer.Outside.GoogleTokenRequests.First();
        Assert.Contains("client_secret=made-up-secret", code);
        Assert.Contains("code_verifier=", code);
        var page = await alex.GetStringAsync("/calendar/calendars", Ct);
        Assert.Contains(">Calendar<", page);
        Assert.Contains(">Club<", page);
        foreach (var notTheirs in new[] { "Blair", "Theirs", "Holidays" }) Assert.DoesNotContain($">{notTheirs}<", page);
        Assert.DoesNotContain(foyer.Outside.GoogleAsked, a => a.Contains("/events?", StringComparison.Ordinal) && a.Contains("summary", StringComparison.Ordinal));
        // Busy: nothing they're free for, or said no to, and nothing cancelled.
        Assert.Equal(["0:", "1:", "2:", "3:"], Titles(await OnAsync(child)));

        await ShareAsync(alex, "Calendar", 3);
        var on = await OnAsync(child);
        Assert.Equal(["0:Swimming", "1:Swimming", "2:Birthday", "2:", "3:Camping"], Titles(on));
        var camping = on.GetProperty("entries").EnumerateArray().Single(e => e.TryGetProperty("title", out var t) && t.GetString() == "Camping");
        Assert.Equal(Day(4), camping.GetProperty("lastDay").GetString());
        Assert.DoesNotContain("Surprise", on.ToString());
        Assert.Contains(foyer.Outside.GoogleAsked, a => a.Contains("singleEvents=true", StringComparison.Ordinal) && a.Contains("pageToken=two", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_client_at_google_nobody_is_offered_it_and_whoever_runs_foyer_is_told()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Foyer:RunBy=alex");
        var (alex, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"));
        Assert.Contains("FOYER_GOOGLE_CLIENT_ID", await alex.GetStringAsync("/connections", Ct));
        Assert.DoesNotContain("Google", await robin.GetStringAsync("/connections", Ct));
        Assert.DoesNotContain("google", await FormsMayLeadToAsync(alex));
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostAsJsonAsync("/v1/connections/google/begin", new { returnTo = "https://foyer.example/connections/google/callback" }, Ct)).StatusCode);
    }

    /// <summary>A browser applies <c>form-action</c> to the redirect after a post too, so the button gets nowhere unless Google is named.</summary>
    [Fact]
    public async Task The_content_policy_lets_the_connect_button_reach_google()
    {
        await using var foyer = await StartAsync(services);
        Assert.Contains(" https://accounts.google.com", await FormsMayLeadToAsync(await foyer.SignInAsync("alex")));
    }

    private static async Task<string> FormsMayLeadToAsync(HttpClient browser)
    {
        using var page = await browser.GetAsync("/connections", Ct);
        return Assert.Single(page.Headers.GetValues("Content-Security-Policy")).Split("; ").Single(d => d.StartsWith("form-action ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wrong_state_a_no_or_half_a_yes_connects_nothing()
    {
        await using var foyer = await StartAsync(services);
        var (alex, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("child-robin"));
        var back = await AgreeAsync(alex);
        Assert.Contains("error=", await BackAsync(alex, "/connections/google/callback?code=made-up&state=another"));
        // The cookie went with that answer; someone else's browser never had it.
        Assert.Contains("error=", await BackAsync(robin, back));
        await AgreeAsync(alex);
        Assert.Equal("/connections", await BackAsync(alex, "/connections/google/callback?error=access_denied&state=x"));
        Assert.Empty(foyer.Outside.GoogleTokenRequests);

        var all = foyer.Outside.GoogleScope;
        foyer.Outside.GoogleScope = all.Split(' ')[0];
        Assert.Contains("tick both", await BackAsync(alex, await AgreeAsync(alex)));
        foyer.Outside.GoogleScope = all;
        Assert.Contains("aria-label=\"Connect Google Calendar\"", await GoogleAsync(alex));
        Assert.DoesNotContain("alex@example.com", await GoogleAsync(alex));

        Assert.Contains("done=connected", await BackAsync(alex, await AgreeAsync(alex)));
        // On a shared tablet Google may offer someone else's account.
        Assert.Contains("Someone else here", await BackAsync(robin, await AgreeAsync(robin)));
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var kept = data.CreateCommand("SELECT secret FROM home.connections");
        Assert.DoesNotContain("google-refresh-token", (string)(await kept.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task A_token_that_has_run_out_is_replaced_and_a_refused_one_is_asked_of_once()
    {
        await using var foyer = await StartAsync(services);
        // Shorter than the five minutes to spare, so each use has to ask for another.
        foyer.Outside.GoogleLasts = 60;
        var alex = await ConnectAsync(foyer);
        Assert.True(await ReadAsync(foyer));
        Assert.Contains(foyer.Outside.GoogleTokenRequests, r => r.Contains("grant_type=refresh_token", StringComparison.Ordinal) && r.Contains("refresh_token=google-refresh-token", StringComparison.Ordinal));
        Assert.Contains("Working.", await GoogleAsync(alex));

        foyer.Outside.GoogleRefreshRefused = "invalid_grant";
        Assert.False(await ReadAsync(foyer));
        Assert.Contains("Needs connecting again.", await GoogleAsync(alex));
        var asked = foyer.Outside.GoogleTokenRequests.Count;
        Assert.False(await ReadAsync(foyer));
        Assert.Equal(asked, foyer.Outside.GoogleTokenRequests.Count);
        Assert.Contains("Connect Google Calendar again", await GoogleAsync(alex));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rateLimitExceeded")]
    [InlineData(HttpStatusCode.Forbidden, "userRateLimitExceeded")]
    public async Task Told_to_slow_down_it_waits(HttpStatusCode status, string reason)
    {
        await using var foyer = await StartAsync(services);
        var alex = await ConnectAsync(foyer);
        Assert.True(await ReadAsync(foyer));
        foyer.Outside.GoogleSays = (status, reason);
        Assert.False(await ReadAsync(foyer));
        var asked = foyer.Outside.GoogleAsked.Count;
        foyer.Outside.GoogleSays = null;
        Assert.False(await ReadAsync(foyer));
        Assert.Equal(asked, foyer.Outside.GoogleAsked.Count);
        Assert.Contains("Not answering.", await GoogleAsync(alex));
    }

    [Fact]
    public async Task Both_at_once_and_removing_one_leaves_the_other()
    {
        await using var foyer = await StartAsync(services);
        Fill(foyer.Outside);
        foyer.Outside.Graph.Add(("calendarView", $$$"""{"value":[{"subject":"Doctor","sensitivity":"normal","showAs":"busy","start":{"dateTime":"{{{Day(5)}}}T02:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"{{{Day(5)}}}T03:00:00.0000000","timeZone":"UTC"}}]}"""));
        foyer.Outside.Graph.Add(("me/calendars?", """{"value":[{"id":"main=","name":"Work","isDefaultCalendar":true}]}"""));
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        Assert.Contains("done=connected", (await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct)).Headers.Location!.OriginalString);
        var page = await alex.GetStringAsync("/calendar/calendars", Ct);
        Assert.Contains(">Google Calendar</small>", page);
        Assert.Contains(">Microsoft 365</small>", page);
        Assert.Equal(["0:", "1:", "2:", "3:", "5:"], Titles(await OnAsync(child)));
        // Reading one never takes the other's away.
        Assert.True(await ReadAsync(foyer));
        Assert.Equal(["0:", "1:", "2:", "3:", "5:"], Titles(await OnAsync(child)));

        Assert.Contains("done=gone", (await ConnectionTests.PostAsync(alex, "/connections/disconnect", ("id", "microsoft-365"))).Headers.Location!.OriginalString);
        Assert.Equal(["0:", "1:", "2:", "3:"], Titles(await OnAsync(child)));
        await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct);
        await alex.GetStringAsync("/calendar/calendars", Ct);
        Assert.Contains("done=gone", (await ConnectionTests.PostAsync(alex, "/connections/disconnect", ("id", "google"))).Headers.Location!.OriginalString);
        Assert.Equal(["5:"], Titles(await OnAsync(child)));
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var left = data.CreateCommand("SELECT count(*) FROM home.calendars WHERE source_id LIKE 'google:%'");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }
}
