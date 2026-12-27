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

    private const string Lists = """{"value":[{"id":"work=","name":"Work"},{"id":"main=","name":"Calendar","isDefaultCalendar":true}]}""";

    private static string Event(string subject, string start, string end, string more = "") =>
        $$"""{"subject":"{{subject}}","start":{"dateTime":"{{start}}.0000000","timeZone":"UTC"},"end":{"dateTime":"{{end}}.0000000","timeZone":"UTC"},"location":{"displayName":"Somewhere"}{{more}}}""";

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
        var page = await browser.GetStringAsync("/calendar", Ct);
        var id = System.Text.RegularExpressions.Regex.Match(page, "id=\"c-([^\"]+)\">" + calendar + "<").Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await ConnectionTests.PostAsync(browser, "/calendar/sharing", ("id", id), ("sharing", $"{sharing}"), ("first", Day(0)))).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_the_parts_have_shows_without_any_calendars(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        var on = await OnAsync(parent);
        Assert.Equal(["0:Roast chicken", "1:Leftovers"], Titles(on));
        Assert.Equal($"{Day(0)}T08:00:00Z", on.GetProperty("entries")[0].GetProperty("startTime").GetString());
        var page = await (await foyer.SignInAsync("alex")).GetStringAsync("/calendar?from=" + Day(0), Ct);
        Assert.Contains("6:00 pm &#xB7; Dinner", page);
        Assert.Contains("Connect Microsoft 365", page);
        foreach (var (first, last) in new[] { ("", Day(1)), (Day(1), Day(0)), (Day(0), Day(62)), ("27/12/2026", Day(1)) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await parent.GetAsync($"/v1/calendar?first_day={first}&last_day={last}", Ct)).StatusCode);
        }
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
        foreach (var odd in new[] { "{}", "[]", """{"value":5}""", """{"value":[],"@odata.nextLink":"https://elsewhere.example/v1.0/me/more"}""", """{"value":[],"@odata.nextLink":"https://graph.microsoft.com.elsewhere.example/v1.0/me"}""" })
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
}
