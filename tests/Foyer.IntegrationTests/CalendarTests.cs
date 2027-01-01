using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>ADR-0010: the shared calendar.</summary>
public sealed class CalendarTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    /// <summary>The next Sunday, when Alpha has a roast at six.</summary>
    private static readonly DateOnly Sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(14 - (int)DateTime.UtcNow.DayOfWeek);
    private static string Day(int after) => Sunday.AddDays(after).ToString("yyyy-MM-dd");

    private const string Lists = """
        {"value":[{"id":"work=","name":"Work","owner":{"address":"Alex@example.com"}},{"id":"main=","name":"Calendar","isDefaultCalendar":true,"owner":{"address":"alex@example.com"}},
        {"id":"blair=","name":"Blair","owner":{"address":"blair@example.com"}},{"id":"whose=","name":"Whose"}]}
        """;

    private static string Event(string subject, string start, string end, string more = "") =>
        $$"""{"subject":"{{subject}}","start":{"dateTime":"{{start}}.0000000","timeZone":"UTC"},"end":{"dateTime":"{{end}}.0000000","timeZone":"UTC"},"location":{"displayName":"Somewhere"}{{(more.Contains("sensitivity", StringComparison.Ordinal) ? "" : ",\"sensitivity\":\"normal\"")}}{{more}}}""";

    /// <summary>Brisbane is ten hours ahead: half past six in the morning UTC is half past four there.</summary>
    private static void Fill(Outside outside)
    {
        outside.Graph.Add(("me/calendars/main=/calendarView", $$"""{"value":[{{string.Join(',',
            Event("Doctor", $"{Day(0)}T06:30:00", $"{Day(0)}T07:00:00", ",\"showAs\":\"busy\""),
            Event("Sam's birthday", $"{Day(1)}T00:00:00", $"{Day(2)}T00:00:00", ",\"isAllDay\":true,\"showAs\":\"free\""),
            Event("Surprise", $"{Day(1)}T01:00:00", $"{Day(1)}T02:00:00", ",\"sensitivity\":\"private\",\"showAs\":\"busy\""),
            Event("Called off", $"{Day(1)}T03:00:00", $"{Day(1)}T04:00:00", ",\"isCancelled\":true"),
            Event("Late show", $"{Day(1)}T12:00:00", $"{Day(1)}T14:00:00", ",\"showAs\":\"busy\""))}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/more?$skip=5"}"""));
        outside.Graph.Add(("me/more", $$"""{"value":[{{Event("Camping", $"{Day(3)}T00:00:00", $"{Day(5)}T00:00:00", ",\"isAllDay\":true,\"showAs\":\"oof\"")}}]}"""));
        outside.Graph.Add(("me/calendars/blair=/calendarView", $$"""{"value":[{{Event("Oncology", $"{Day(2)}T01:00:00", $"{Day(2)}T02:00:00", ",\"showAs\":\"busy\"")}}]}"""));
        outside.Graph.Add(("me/calendars/whose=/calendarView", $$"""{"value":[{{Event("Whose", $"{Day(2)}T01:00:00", $"{Day(2)}T02:00:00", ",\"showAs\":\"busy\"")}}]}"""));
        outside.Graph.Add(("me/calendars/work=/calendarView", """{"value":[]}"""));
        outside.Graph.Add(("me/calendars?", Lists));
    }

    private static async Task<HttpClient> ConnectAsync(Arrangement foyer)
    {
        var alex = await foyer.SignInAsync("alex");
        Assert.Contains("done=connected", (await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct)).Headers.Location!.OriginalString);
        return alex;
    }

    private static async Task<JsonElement> OnAsync(HttpClient http, int from = 0, int to = 6) => await http.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={Day(from)}&last_day={Day(to)}", Ct);
    private static List<string> Titles(JsonElement on) => [.. on.GetProperty("entries").EnumerateArray().Select(e => $"{DateOnly.Parse(e.GetProperty("firstDay").GetString()!).DayNumber - Sunday.DayNumber}:{e.GetProperty("title").GetString()}")];

    private static async Task ShareAsync(HttpClient browser, string calendar, int sharing)
    {
        var page = await browser.GetStringAsync("/calendar/calendars", Ct);
        var id = System.Text.RegularExpressions.Regex.Match(page, "id=\"c-([^\"]+)\">" + calendar + "<").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await ConnectionTests.PostAsync(browser, "/calendar/sharing", ("id", id), ("sharing", $"{sharing}"))).StatusCode);
    }

    private static async Task ChooseAsync(HttpClient http, string id, bool on) => (await http.PutAsJsonAsync("/v1/people/me/settings/" + id, new { value = on ? "true" : "false" }, Ct)).EnsureSuccessStatusCode();

    /// <summary>A kind, or the whole part, is off one person's calendar at once. A part that's off isn't asked, so a stopped one isn't said to be missing either.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Each_person_chooses_what_shows_on_theirs(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await ChooseAsync(child, "alpha.calendar_leftovers", false);
        Assert.Equal(["0:Roast chicken"], Titles(await OnAsync(child)));
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(parent)));
        await ChooseAsync(child, "alpha.on_calendar", false);
        Assert.Empty(Titles(await OnAsync(child)));
        await ChooseAsync(child, "alpha.on_calendar", true);
        Assert.Equal(["0:Roast chicken"], Titles(await OnAsync(child)));
        // Nobody sets it for the home, which has none.
        Assert.Equal(HttpStatusCode.NotFound, (await parent.PutAsJsonAsync("/v1/settings/alpha.on_calendar", new { value = "false" }, Ct)).StatusCode);
        if (!split) return;
        await ChooseAsync(child, "alpha.on_calendar", false);
        await foyer.StopOneAsync("alpha");
        Assert.DoesNotContain("alpha", (await OnAsync(child)).GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("alpha", (await OnAsync(parent)).GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The page has a switch for each, in their own names, and a plain form saves them.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_shows_is_chosen_on_a_page_of_its_own(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("href=\"/calendar/shows\"", await robin.GetStringAsync("/calendar", Ct));
        var page = await robin.GetStringAsync("/calendar/shows", Ct);
        foreach (var id in (string[])["alpha.on_calendar", "alpha.calendar_leftovers"]) Assert.Matches($"name=\"on\" value=\"{id}\" checked", page);
        Assert.Contains("Choose which leftovers</a><small>1 leftover hidden</small>", page);
        // Beta puts nothing on it.
        Assert.DoesNotContain("beta.", page);

        var saved = await ConnectionTests.PostAsync(robin, "/calendar/shows", ("listed", "alpha.on_calendar"), ("listed", "alpha.calendar_leftovers"), ("listed", "home.week_starts"), ("on", "alpha.on_calendar"));
        Assert.Equal("/calendar/shows?saved=true", saved.Headers.Location?.OriginalString);
        page = await robin.GetStringAsync("/calendar/shows?saved=true", Ct);
        Assert.Contains("Saved.", page);
        Assert.Matches("value=\"alpha.on_calendar\" checked", page);
        Assert.DoesNotMatch("name=\"on\" value=\"alpha.calendar_leftovers\" checked", page);
        Assert.Contains("Roast chicken", await robin.GetStringAsync("/calendar?from=" + Day(0), Ct));
        Assert.DoesNotContain("Leftovers", await robin.GetStringAsync("/calendar?from=" + Day(0), Ct));
        // Not without the form's token, and not of a part that's off.
        Assert.Equal(HttpStatusCode.BadRequest, (await robin.PostAsync("/calendar/shows", new FormUrlEncodedContent([new("listed", "alpha.on_calendar")]), Ct)).StatusCode);
        var alex = await foyer.SignInAsync("alex");
        Assert.Matches("name=\"on\" value=\"alpha.calendar_leftovers\" checked", await alex.GetStringAsync("/calendar/shows", Ct));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_the_parts_have_shows_without_any_calendars(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        var on = await OnAsync(parent);
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(on));
        Assert.Equal($"{Day(0)}T08:00:00Z", on.GetProperty("entries")[0].GetProperty("startTime").GetString());
        var alex = await foyer.SignInAsync("alex");
        Assert.Contains("6:00 pm &#xB7; Dinner", await alex.GetStringAsync("/calendar?from=" + Day(0), Ct));
        Assert.Contains("Connect Microsoft 365", await alex.GetStringAsync("/calendar/calendars", Ct));
        foreach (var (first, last) in new[] { ("", Day(1)), (Day(1), Day(0)), (Day(0), Day(62)), ("27/12/2026", Day(1)) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await parent.GetAsync($"/v1/calendar?first_day={first}&last_day={last}", Ct)).StatusCode);
        }
    }

    /// <summary>Dinner is at six at home. Far enough west, that's still the day before.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_away_sees_the_days_and_times_where_they_are(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PatchAsJsonAsync("/v1/time-zone", new { device = "Mars/Base" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PatchAsJsonAsync("/v1/time-zone", new { chosen = "Etc/GMT+3" }, Ct)).StatusCode);
        async Task<string> InUseAsync(HttpClient who) => (await who.GetFromJsonAsync<JsonElement>("/v1/time-zone", Ct)).GetProperty("inUse").GetString()!;
        Assert.Equal("Australia/Brisbane", await InUseAsync(parent));

        // Where the device is, until they choose; and nobody else's changes.
        (await parent.PatchAsJsonAsync("/v1/time-zone", new { device = "Pacific/Kiritimati" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Pacific/Kiritimati", await InUseAsync(parent));
        Assert.Equal("Australia/Brisbane", await InUseAsync(child));
        // Six in the evening in Brisbane is ten at night there: still Sunday.
        await Arrangement.SettleAsync();
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(parent)));

        // In Honolulu it's ten at night the day before.
        (await parent.PatchAsJsonAsync("/v1/time-zone", new { chosen = "Pacific/Honolulu" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var on = await OnAsync(parent, -1, 1);
        // The time moves with them. A day without one doesn't.
        Assert.Equal(["-1:Roast chicken", "1:Leftovers"], Titles(on));
        Assert.Equal($"{Day(0)}T08:00:00Z", on.GetProperty("entries")[0].GetProperty("startTime").GetString());
        // Asked for only that Saturday, a dinner on home's Sunday is still found, and it's not on Sunday.
        Assert.Equal(["-1:Roast chicken"], Titles(await OnAsync(parent, -1, -1)));
        Assert.Empty(Titles(await OnAsync(parent, 0, 0)));
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(child)));

        (await parent.PatchAsJsonAsync("/v1/time-zone", new { chosen = "" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Pacific/Kiritimati", await InUseAsync(parent));
        // Any part can ask, wherever it runs.
        await using var scope = foyer.Of("alpha").Services.CreateAsyncScope();
        var zones = scope.ServiceProvider.GetRequiredService<IZones>();
        Assert.Equal("Australia/Brisbane", zones.Home.Id);
        Assert.Equal("Australia/Brisbane", (await zones.OfAsync("nobody we know", Ct)).Id);
    }

    [Fact]
    public async Task Only_whats_shared_is_asked_for_kept_or_shown()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        var page = await alex.GetStringAsync("/calendar?from=" + Day(0), Ct);
        // To begin with, busy and no more: the rest isn't even asked for.
        Assert.DoesNotContain("Doctor", page);
        Assert.Contains("4:30 pm to 5:00 pm", page);
        // What Blair shares with Alex in Outlook is Blair's to share here, and one that could be anyone's waits for a yes.
        Assert.DoesNotContain(">Blair<", await alex.GetStringAsync("/calendar/calendars", Ct));
        Assert.DoesNotContain(foyer.Outside.GraphAsked, a => a.Contains("blair=", StringComparison.Ordinal) || a.Contains("whose=", StringComparison.Ordinal));
        Assert.DoesNotContain(foyer.Outside.GraphAsked, a => a.Contains("calendarView", StringComparison.Ordinal) && a.Contains("subject", StringComparison.Ordinal));
        Assert.Equal(["0:", "0:Roast chicken", "1:", "1:", "1:Leftovers", "3:"], Titles(await OnAsync(child)));

        await ShareAsync(alex, "Calendar", 3);
        var on = await OnAsync(child);
        Assert.Equal(["0:Doctor", "0:Roast chicken", "1:Sam&", "1:", "1:Late show", "1:Leftovers", "3:Camping"], Titles(on).Select(t => t.Replace("'s birthday", "&")));
        var camping = on.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("title").GetString() == "Camping");
        Assert.Equal((Day(4), "Somewhere"), (camping.GetProperty("lastDay").GetString(), camping.GetProperty("detail").GetString()));
        // Ending at midnight, it isn't on the next day too; one over several days is on each, and found from the middle.
        Assert.Equal(["3:Camping"], Titles(await OnAsync(child, 4, 5)));
        Assert.DoesNotContain("Surprise", await child.GetStringAsync($"/v1/calendar?first_day={Day(0)}&last_day={Day(6)}", Ct));

        // Taken back, nothing of it is left anywhere.
        await ShareAsync(alex, "Calendar", 1);
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(child)));
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var left = data.CreateCommand("SELECT count(*) FROM home.calendar_events");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Calendars_are_their_owners_and_go_when_disconnected()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        var alex = await ConnectAsync(foyer);
        await ShareAsync(alex, "Calendar", 3);
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var find = data.CreateCommand("SELECT id FROM home.calendars WHERE is_main");
        var id = await find.ExecuteScalarAsync(Ct);
        using var other = await foyer.ApiAsync("child");
        Assert.DoesNotContain("Work", await other.GetStringAsync("/v1/calendars", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsJsonAsync($"/v1/calendars/{id}", new { sharing = "CALENDAR_SHARING_NONE" }, Ct)).StatusCode);

        // Microsoft away: the last copy stays, and connecting again keeps what was chosen.
        foyer.Outside.Answering = false;
        Assert.Contains("0:Doctor", Titles(await OnAsync(other)));
        foyer.Outside.Answering = true;
        await using (var old = data.CreateCommand("UPDATE home.calendars SET read_at = now() - interval '2 hours'")) await old.ExecuteNonQueryAsync(Ct);
        Assert.Equal("alex", (await OnAsync(other)).GetProperty("behind")[0].GetProperty("personName").GetString(), ignoreCase: true);
        await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct);
        Assert.Contains("0:Doctor", Titles(await OnAsync(other)));

        Assert.Contains("done=gone", (await ConnectionTests.PostAsync(alex, "/connections/disconnect", ("id", "microsoft-365"))).Headers.Location!.OriginalString);
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(other)));
        await using var left = data.CreateCommand("SELECT (SELECT count(*) FROM home.calendars) + (SELECT count(*) FROM home.calendar_events)");
        Assert.Equal(0L, await left.ExecuteScalarAsync(Ct));
    }

    /// <summary>Odd answers never empty a calendar, and the token goes only to Graph.</summary>
    [Fact]
    public async Task An_odd_answer_leaves_the_last_copy()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        await alex.GetStringAsync("/calendar", Ct);
        var was = Titles(await OnAsync(child));
        Assert.Contains("0:", was);
        foreach (var odd in new[] { "{}", "[]", """{"value":5}""", """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/https://elsewhere.example/x"}""", """{"value":[],"@odata.nextLink":"https://elsewhere.example/v1.0/me/more"}""", """{"value":[],"@odata.nextLink":"https://graph.microsoft.com.elsewhere.example/v1.0/me"}""" })
        {
            foyer.Outside.Graph.Clear();
            foyer.Outside.Graph.AddRange([("calendarView", odd), ("me/calendars?", Lists)]);
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var whose = data.CreateCommand("SELECT person_id FROM home.connections");
            Assert.False(await scope.ServiceProvider.GetRequiredService<Host.Calendar.CalendarReader>().ReadAsync((Guid)(await whose.ExecuteScalarAsync(Ct))!, Ct));
            Assert.Equal(was, Titles(await OnAsync(child)));
        }
    }

    private static async Task<bool> ReadAsync(Arrangement foyer)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var whose = data.CreateCommand("SELECT person_id FROM home.connections");
        return await scope.ServiceProvider.GetRequiredService<Host.Calendar.CalendarReader>().ReadAsync((Guid)(await whose.ExecuteScalarAsync(Ct))!, Ct);
    }

    /// <summary>One the service lists no more keeps its owner's choice, and a list that can't be one changes nothing.</summary>
    [Fact]
    public async Task A_calendar_that_comes_back_is_shared_as_it_was()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        await ShareAsync(alex, "Work", 1);
        await ShareAsync(alex, "Calendar", 3);
        var lists = foyer.Outside.Graph.FindIndex(g => g.Has == "me/calendars?");
        foyer.Outside.Graph[lists] = ("me/calendars?", """{"value":[]}""");
        Assert.False(await ReadAsync(foyer));
        Assert.Contains("0:Doctor", Titles(await OnAsync(child)));
        foyer.Outside.Graph[lists] = ("me/calendars?", """{"value":[{"id":"main=","name":"Calendar","isDefaultCalendar":true}]}""");
        Assert.True(await ReadAsync(foyer));
        Assert.DoesNotContain(">Work<", await alex.GetStringAsync("/calendar/calendars", Ct));
        foyer.Outside.Graph[lists] = ("me/calendars?", Lists);
        Assert.True(await ReadAsync(foyer));
        Assert.DoesNotContain(foyer.Outside.GraphAsked, a => a.Contains("work=", StringComparison.Ordinal) && a.Contains("subject", StringComparison.Ordinal));
        Assert.Matches("(?s)>Work<.*?value=\"1\" selected", await alex.GetStringAsync("/calendar/calendars", Ct));
    }

    /// <summary>Half an emoji or a zero in one title, or one calendar gone, takes neither the others nor the page.</summary>
    [Fact]
    public async Task One_bad_calendar_takes_only_itself()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        await alex.GetStringAsync("/calendar", Ct);
        var work = foyer.Outside.Graph.FindIndex(g => g.Has.Contains("work=", StringComparison.Ordinal));
        foyer.Outside.Graph[work] = (foyer.Outside.Graph[work].Has, $$"""{"value":[{{Event("Half \\ud83d", $"{Day(4)}T01:00:00", $"{Day(4)}T02:00:00")}},{{Event("Ze\\u0000ro", $"{Day(4)}T03:00:00", $"{Day(4)}T04:00:00")}}]}""");
        await ShareAsync(alex, "Work", 3);
        Assert.Equal(["3:", "4:No title", "4:Zero"], Titles(await OnAsync(child, 4, 4)).Order(StringComparer.Ordinal));

        foyer.Outside.Graph[work] = (foyer.Outside.Graph[work].Has, "404");
        Assert.False(await ReadAsync(foyer));
        Assert.Contains("Working. Last used", await alex.GetStringAsync("/connections", Ct));
        Assert.Contains("4:Zero", Titles(await OnAsync(child, 4, 4)));
    }

    /// <summary>Microsoft away as they choose: less takes effect at once, more keeps what there was, and nobody's told there's nothing on.</summary>
    [Fact]
    public async Task Choosing_while_microsoft_is_away_says_its_not_all_there()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        await alex.GetStringAsync("/calendar", Ct);
        foyer.Outside.Answering = false;
        await ShareAsync(alex, "Calendar", 3);
        var on = await OnAsync(child);
        Assert.Contains("0:", Titles(on));
        Assert.False(on.GetProperty("behind")[0].TryGetProperty("readTime", out var read) && read.ValueKind != JsonValueKind.Null);
        Assert.Contains("been read yet", await alex.GetStringAsync("/calendar", Ct));
        foyer.Outside.Answering = true;
        Assert.True(await ReadAsync(foyer));
        foyer.Outside.Answering = false;
        await ShareAsync(alex, "Calendar", 2);
        Assert.DoesNotContain("Doctor", string.Join(' ', Titles(await OnAsync(child))));
    }

    /// <summary>All of it goes or none, and what's left without a connection is never on show.</summary>
    [Fact]
    public async Task Disconnecting_is_all_or_nothing()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        var alex = await ConnectAsync(foyer);
        await ShareAsync(alex, "Calendar", 3);
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var stuck = data.CreateCommand("CREATE FUNCTION home.no() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no'; END $$; CREATE TRIGGER no BEFORE DELETE ON home.calendars FOR EACH ROW EXECUTE FUNCTION home.no()")) await stuck.ExecuteNonQueryAsync(Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, (await ConnectionTests.PostAsync(alex, "/connections/disconnect", ("id", "microsoft-365"))).StatusCode);
        Assert.Contains("Working. Last used", await alex.GetStringAsync("/connections", Ct));
        await using (var bare = data.CreateCommand("DELETE FROM home.connections")) await bare.ExecuteNonQueryAsync(Ct);
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(await OnAsync(child)));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_is_never_asked_for_more_than_two_months(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.BadRequest, (await child.GetAsync("/alpha/_parts/dates?first=0001-01-01&last=8000-01-01", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await child.GetAsync("/alpha/_parts/dates?first=2026-12-27&last=2026-12-26", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/alpha/_parts/dates?first=2026-12-27&last=2027-01-26", Ct)).StatusCode);
    }

    /// <summary>Month to begin with, then what the device last chose. An address that says which is always that one.</summary>
    [Fact]
    public async Task The_view_chosen_is_kept_on_the_device()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> ViewAsync(string address) => System.Text.RegularExpressions.Regex.Match(await alex.GetStringAsync(address, Ct), "aria-current=\"page\">(Month|Week|List)<").Groups[1].Value;
        Assert.Equal("Month", await ViewAsync("/calendar"));
        Assert.Equal("Week", await ViewAsync("/calendar?view=week"));
        Assert.Equal("Week", await ViewAsync("/calendar"));
        // An old address is the list it was, and changes nothing.
        Assert.Equal("List", await ViewAsync("/calendar?from=" + Day(0)));
        Assert.Equal("Week", await ViewAsync("/calendar"));
        // What nobody could have chosen shows today, not an error.
        Assert.Equal("Month", await ViewAsync("/calendar?view=month&first=0001-01-01&day=9999-12-31"));
        Assert.Equal("Month", await ViewAsync("/calendar?view=decade&first=soon"));
    }

    /// <summary>Its own setting, for the household: the calendar follows at once, and only an adult changes it.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Weeks_start_on_the_day_the_household_chose(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var alex = await foyer.SignInAsync("alex");
        async Task<string> FirstAsync(string view) => System.Text.RegularExpressions.Regex.Match(await alex.GetStringAsync($"/calendar?view={view}", Ct), "id=\"p-([^\"]+)\"").Groups[1].Value;
        Assert.Equal(DayOfWeek.Monday, DateOnly.Parse(await FirstAsync("month")).DayOfWeek);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync("/v1/settings/home.week_starts", new { value = "Saturday" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync("/v1/settings/home.week_starts", new { value = "Someday" }, Ct)).StatusCode);
        (await parent.PutAsJsonAsync("/v1/settings/home.week_starts", new { value = "Saturday" }, Ct)).EnsureSuccessStatusCode();
        foreach (var view in new[] { "month", "week" }) Assert.Equal(DayOfWeek.Saturday, DateOnly.Parse(await FirstAsync(view)).DayOfWeek);
        // Any part can ask, wherever it runs, within a couple of seconds.
        await Task.Delay(3000, Ct);
        Assert.Equal(DayOfWeek.Saturday, foyer.Of("alpha").Services.GetRequiredService<IWeeks>().Home);
        Assert.Contains("weeks start on Saturday", await alex.GetStringAsync("/calendar/calendars", Ct));
        Assert.DoesNotContain("Change it in Settings", await (await foyer.SignInAsync("child-robin")).GetStringAsync("/calendar/calendars", Ct));
    }

    /// <summary>Each to their own, a child too: it's theirs alone, whatever the household then chooses, until they follow it again.</summary>
    [Theory, MemberData(nameof(Both)), SettingAttribute("home.week_starts")]
    public async Task Weeks_start_on_the_day_a_person_chose_for_themselves(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        const string Mine = "/v1/people/me/settings";
        async Task<(string Value, string? Chosen, string Household)> HasAsync(HttpClient http)
        {
            var one = (await http.GetFromJsonAsync<JsonElement>(Mine, Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "home.week_starts");
            Assert.Equal(7, one.GetProperty("choices").GetArrayLength());
            return (one.GetProperty("value").GetString()!, one.TryGetProperty("chosen", out var c) ? c.GetString() : null, one.GetProperty("household").GetString()!);
        }

        Assert.Equal(("Monday", null, "Monday"), await HasAsync(child));
        (await child.PutAsJsonAsync(Mine + "/home.week_starts", new { value = "Sunday" }, Ct)).EnsureSuccessStatusCode();
        (await parent.PutAsJsonAsync("/v1/settings/home.week_starts", new { value = "Saturday" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((("Sunday", "Sunday", "Saturday"), ("Saturday", null, "Saturday")), (await HasAsync(child), await HasAsync(parent)));
        Assert.Equal(HttpStatusCode.BadRequest, (await child.PutAsJsonAsync(Mine + "/home.week_starts", new { value = "Someday" }, Ct)).StatusCode);
        // The home's alone, one there's no such thing as, and one with an address of its own.
        foreach (var no in new[] { "home.assistants", "home.nothing", "home.time_zone" }) Assert.Equal(HttpStatusCode.NotFound, (await parent.PutAsJsonAsync($"{Mine}/{no}", new { value = "true" }, Ct)).StatusCode);
        (await child.PutAsJsonAsync(Mine + "/home.week_starts", new { }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(("Saturday", null, "Saturday"), await HasAsync(child));

        // From the page, and on the calendar.
        using var robin = await foyer.SignInAsync("child-robin");
        async Task<DayOfWeek> FirstAsync(HttpClient http) => DateOnly.Parse(System.Text.RegularExpressions.Regex.Match(await http.GetStringAsync("/calendar?view=month", Ct), "id=\"p-([^\"]+)\"").Groups[1].Value).DayOfWeek;
        var token = System.Text.RegularExpressions.Regex.Match(await robin.GetStringAsync("/calendar/calendars", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await robin.PostAsync("/calendar/weeks", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("day", "Wednesday")]), Ct)).StatusCode);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Equal((DayOfWeek.Wednesday, DayOfWeek.Saturday), (await FirstAsync(robin), await FirstAsync(alex)));
    }

    /// <summary>This month's days that are over are read too, and what's kept of them is only what's shared.</summary>
    [Fact]
    public async Task Six_weeks_back_are_asked_for()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        var alex = await ConnectAsync(foyer);
        await alex.GetStringAsync("/calendar", Ct);
        var asked = foyer.Outside.GraphAsked.First(a => a.Contains("calendarView", StringComparison.Ordinal));
        Assert.Contains($"startDateTime={DateTime.UtcNow.AddDays(-45):yyyy-MM-dd}T00:00:00Z", asked);
        Assert.DoesNotContain("subject", asked);
    }

    /// <summary>Someone's own that's only busy shows no more of itself on any view, nor in its details.</summary>
    [Theory, InlineData("month"), InlineData("week"), InlineData("list")]
    public async Task Busy_is_only_busy_in_every_view(string view)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        var alex = await ConnectAsync(foyer);
        await ShareAsync(alex, "Calendar", 3);
        var page = await alex.GetStringAsync($"/calendar?view={view}&first={Day(1)}&day={Day(1)}", Ct);
        Assert.Contains("Late show", page);
        Assert.Contains("Busy", page);
        Assert.DoesNotContain("Surprise", page);
        await ShareAsync(alex, "Calendar", 2);
        page = await alex.GetStringAsync($"/calendar?view={view}&first={Day(1)}&day={Day(1)}", Ct);
        Assert.Contains("Busy", page);
        foreach (var not in new[] { "Late show", "Doctor", "Somewhere", "Camping" }) Assert.DoesNotContain(not, page);
    }

    /// <summary>A part that's gone is said on every view, and the calendars' own are still there.</summary>
    [Fact]
    public async Task A_part_not_answering_is_said_on_every_view()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        using var alex = await foyer.SignInAsync("alex");
        await foyer.StopOneAsync("alpha");
        // Only a part that has dates is ever asked: Alpha.
        foreach (var view in new[] { "month", "week", "list" })
        {
            var page = WebUtility.HtmlDecode(await alex.GetStringAsync($"/calendar?view={view}", Ct));
            Assert.Contains("Alpha isn't available just now", page);
            Assert.Contains("Nothing on that could be read.", page);
            Assert.DoesNotMatch("(?i)nothing on(?! that could be read)", page);
            // Said before what's on, where it's seen.
            Assert.True(page.IndexOf("Alpha isn't", StringComparison.Ordinal) < page.IndexOf("Nothing on", StringComparison.OrdinalIgnoreCase));
        }

        var piece = WebUtility.HtmlDecode(await alex.GetStringAsync($"/calendar/day?day={Day(1)}", Ct));
        Assert.Contains("Alpha isn't available just now", piece);
        Assert.Contains("Nothing on that could be read.", piece);
    }

    private static List<string> Unread(JsonElement on) => on.TryGetProperty("unreadDays", out var days) ? [.. days.EnumerateArray().Select(d => d.GetString()!)] : [];

    /// <summary>A day is only free when every calendar's copy has it.</summary>
    [Fact]
    public async Task Days_a_copy_doesnt_reach_are_said()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        Fill(foyer.Outside);
        using var child = await foyer.ApiAsync("child");
        Assert.Empty(Unread(await OnAsync(child)));
        var alex = await ConnectAsync(foyer);
        await alex.GetStringAsync("/calendar", Ct);
        Assert.True(await ReadAsync(foyer));
        Assert.Empty(Unread(await OnAsync(child, -40, 0)));

        // As one read before Foyer started: a week back from then, and not as far ahead.
        foyer.Outside.Answering = false;
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var old = data.CreateCommand("UPDATE home.calendars SET read_at = now() - interval '20 days'")) await old.ExecuteNonQueryAsync(Ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber - Sunday.DayNumber;
        Assert.Contains(Day(today - 30), Unread(await OnAsync(child, today - 30, today)));
        Assert.DoesNotContain(Day(today), Unread(await OnAsync(child, today - 30, today)));
        Assert.Contains(Day(today + 80), Unread(await OnAsync(child, today + 40, today + 80)));
        Assert.DoesNotContain(Day(today + 60), Unread(await OnAsync(child, today + 40, today + 80)));

        await using (var never = data.CreateCommand("UPDATE home.calendars SET read_at = NULL WHERE is_main")) await never.ExecuteNonQueryAsync(Ct);
        Assert.Equal(7, Unread(await OnAsync(child)).Count);
        // Connected, and its list was never read: nothing is known of it.
        await using (var none = data.CreateCommand("DELETE FROM home.calendars")) await none.ExecuteNonQueryAsync(Ct);
        var on = await OnAsync(child);
        Assert.Equal(7, Unread(on).Count);
        Assert.Equal("alex", on.GetProperty("behind")[0].GetProperty("personName").GetString(), ignoreCase: true);
    }

    /// <summary>A page fetched ahead, as a finger lands, isn't a choice; js/foyer.js keeps it once the press is made.</summary>
    [Fact]
    public async Task A_page_fetched_ahead_doesnt_choose_the_view()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var early = new HttpRequestMessage(HttpMethod.Get, "/calendar?view=week");
        early.Headers.Add("X-Foyer-Live", "1");
        using var answer = await alex.SendAsync(early, Ct);
        Assert.False(answer.Headers.TryGetValues("Set-Cookie", out var set) && set.Any(c => c.StartsWith("foyer.calendar=", StringComparison.Ordinal)));
        Assert.Contains("aria-current=\"page\">Month<", await alex.GetStringAsync("/calendar", Ct));
    }

    [Fact]
    public async Task A_days_piece_is_only_for_those_signed_in_and_has_only_that_day()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        var piece = await alex.GetStringAsync($"/calendar/day?day={Day(0)}", Ct);
        Assert.StartsWith("<div id=\"day-on\"", piece.TrimStart());
        Assert.Contains("Roast chicken", piece);
        Assert.DoesNotContain("Leftovers", piece);
        using var nobody = foyer.NewBrowser();
        Assert.DoesNotContain("Roast chicken", await (await nobody.GetAsync($"/calendar/day?day={Day(0)}", Ct)).Content.ReadAsStringAsync(Ct));
    }
}
