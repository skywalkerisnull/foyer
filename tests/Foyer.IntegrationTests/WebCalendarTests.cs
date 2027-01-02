using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Calendar;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0010: a calendar added by its address on the web.</summary>
public sealed class WebCalendarTests(Services services)
{
    private const string Path = "/private-5ecret/basic.ics", Address = "webcal://calendars.example" + Path;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static string Range => $"/v1/calendar?first_day={Today.AddDays(-1):yyyy-MM-dd}&last_day={Today.AddDays(20):yyyy-MM-dd}";

    private static string File(params string[] events) => $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Hill School\r\n{string.Concat(events)}END:VCALENDAR\r\n";
    private static string Event(string title, int day, string more = "") => $"BEGIN:VEVENT\r\nUID:{title}\r\nDTSTART;VALUE=DATE:{Today.AddDays(day):yyyyMMdd}\r\nSUMMARY:{title}\r\n{more}END:VEVENT\r\n";
    private static async Task<JsonElement> AddAsync(HttpClient api, string address = Address, string name = "", int sharing = 3, int status = 200)
    {
        using var answer = await api.PostAsJsonAsync("/v1/calendars", new { address, name, sharing }, Ct);
        var said = await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((status, said.ToString()), ((int)answer.StatusCode, said.ToString()));
        return said;
    }

    private static async Task<List<JsonElement>> OnAsync(HttpClient api) => [.. (await api.GetFromJsonAsync<JsonElement>(Range, Ct)).GetProperty("entries").EnumerateArray().Where(e => e.GetProperty("part").GetString() == "")];
    private static async Task<string[]> TitlesAsync(HttpClient api) => [.. (await OnAsync(api)).Select(e => e.GetProperty("title").GetString()!)];

    [Fact]
    public async Task It_is_added_read_shared_and_removed_and_its_address_is_told_to_nobody()
    {
        var heard = new Listener();
        await using var foyer = await Arrangement.StartAsync(services, false, null, null, s => s.AddSingleton<ILoggerProvider>(heard), "--Logging:LogLevel:Default=Trace");
        using var alex = await foyer.ApiAsync("parent");
        using var robin = await foyer.ApiAsync("child");
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2, "LOCATION:Oval\r\n"), Event("Interview", 3, "CLASS:PRIVATE\r\n")));

        var added = await AddAsync(alex);
        var id = added.GetProperty("id").GetString()!;
        Assert.Equal(("Hill School", true), (added.GetProperty("name").GetString(), added.GetProperty("fromWeb").GetBoolean()));
        foreach (var who in new[] { alex, robin })
        {
            var on = await OnAsync(who);
            Assert.Equal(["Sports day", ""], on.Select(e => e.GetProperty("title").GetString()));
            Assert.Equal(("Hill School", "Oval", $"{Today.AddDays(2):yyyy-MM-dd}"), (on[0].GetProperty("calendarName").GetString(), on[0].GetProperty("detail").GetString(), on[0].GetProperty("firstDay").GetString()));
        }

        // The same one again, however it's written.
        Assert.Contains("already", (await AddAsync(alex, "https://calendars.example" + Path, status: 400)).ToString(), StringComparison.Ordinal);
        // Nobody else's to see to.
        Assert.Empty((await robin.GetFromJsonAsync<JsonElement>("/v1/calendars", Ct)).GetProperty("calendars").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await robin.DeleteAsync("/v1/calendars/" + id, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await robin.PatchAsJsonAsync("/v1/calendars/" + id, new { sharing = 1 }, Ct)).StatusCode);

        (await alex.PatchAsJsonAsync("/v1/calendars/" + id, new { sharing = 2 }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["", ""], await TitlesAsync(alex));
        (await alex.PatchAsJsonAsync("/v1/calendars/" + id, new { sharing = 1 }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await TitlesAsync(alex));
        (await alex.PatchAsJsonAsync("/v1/calendars/" + id, new { sharing = 3 }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["Sports day", ""], await TitlesAsync(alex));

        await using var db = NpgsqlDataSource.Create(foyer.Database);
        async Task<string> AskAsync(string sql)
        {
            await using var ask = db.CreateCommand(sql);
            return (await ask.ExecuteScalarAsync(Ct))?.ToString() ?? "";
        }

        Assert.DoesNotContain("5ecret", await AskAsync("SELECT string_agg(c::text, ' ') FROM home.calendars c"), StringComparison.Ordinal);
        Assert.DoesNotContain("5ecret", (await alex.GetFromJsonAsync<JsonElement>("/v1/calendars", Ct)).ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(heard.Said);
        Assert.DoesNotContain(heard.Said, s => s.Contains("5ecret", StringComparison.Ordinal));

        (await alex.DeleteAsync("/v1/calendars/" + id, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await TitlesAsync(alex));
        Assert.Equal("0", await AskAsync("SELECT (SELECT count(*) FROM home.calendar_events) + (SELECT count(*) FROM home.calendars)"));
    }

    [Fact]
    public async Task One_that_cannot_be_read_says_why_and_keeps_its_last_copy()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        foyer.Outside.Calendars["/page"] = (HttpStatusCode.OK, "<html>Subscribe!</html>");
        foyer.Outside.Calendars["/closed"] = (HttpStatusCode.Forbidden, "");
        foreach (var (address, why) in new[] { ("https://calendars.example/page", "ending in .ics"), ("https://calendars.example/closed", "isn't open"), ("https://calendars.example/gone", "no calendar"), ("not an address", "whole address") })
        {
            Assert.Contains(why, (await AddAsync(alex, address, status: 400)).ToString(), StringComparison.Ordinal);
        }

        await AddAsync(alex, sharing: 0, status: 400);
        Assert.Empty((await alex.GetFromJsonAsync<JsonElement>("/v1/calendars", Ct)).GetProperty("calendars").EnumerateArray());

        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2)));
        var id = Guid.Parse((await AddAsync(alex, name: " School ")).GetProperty("id").GetString()!);
        async Task<bool> ReadAsync()
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<Host.Calendar.WebCalendars>().ReadAsync(id, Ct);
        }

        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2))[..60]);
        Assert.False(await ReadAsync());
        Assert.Equal(["Sports day"], await TitlesAsync(alex));
        var mine = (await alex.GetFromJsonAsync<JsonElement>("/v1/calendars", Ct)).GetProperty("calendars")[0];
        Assert.Equal("School", mine.GetProperty("name").GetString());
        Assert.NotEqual("", mine.GetProperty("problem").GetString());

        // Hours of that, and the page says how old it is.
        await using var db = NpgsqlDataSource.Create(foyer.Database);
        await using (var old = db.CreateCommand("UPDATE home.calendars SET read_at = now() - interval '5 hours'")) await old.ExecuteNonQueryAsync(Ct);
        Assert.Equal("School", (await alex.GetFromJsonAsync<JsonElement>(Range, Ct)).GetProperty("behind")[0].GetProperty("calendarName").GetString());

        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Fete", 4)));
        Assert.True(await ReadAsync());
        Assert.Equal(["Fete"], await TitlesAsync(alex));
        var after = await alex.GetFromJsonAsync<JsonElement>("/v1/calendars", Ct);
        Assert.Equal("", after.GetProperty("calendars")[0].GetProperty("problem").GetString());
        Assert.Empty((await alex.GetFromJsonAsync<JsonElement>(Range, Ct)).GetProperty("behind").EnumerateArray());
    }

    /// <summary>With the fetcher it really has: nothing inside the home is asked.</summary>
    [Theory, InlineData("https://127.0.0.1:1/a.ics"), InlineData("https://192.168.1.1/a.ics"), InlineData("https://localhost/a.ics"), InlineData("https://[::1]/a.ics")]
    public async Task An_address_inside_the_home_is_never_fetched(string address)
    {
        using var http = new HttpClient(SafeHttp.CreateHandler());
        Assert.Contains("not a public address", (await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(address, Ct))).Message, StringComparison.Ordinal);
    }

    [Fact]
    [Setting("home.web_calendars_each"), Setting("home.web_calendar_events"), Setting("home.web_calendar_size"), Setting("home.web_calendar_refresh"), Setting("home.web_calendar_late")]
    public async Task How_many_how_big_and_how_often_is_as_whoever_runs_Foyer_says()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, null, s =>
        {
            // Only the one made here reads them.
            foreach (var own in s.Where(d => d.ImplementationType == typeof(Foyer.Host.Due.DueLoop)).ToList()) s.Remove(own);
        }, "--Home:WebCalendarsEach=1", "--Home:WebCalendarEvents=500", "--Home:WebCalendarSize=1048576", "--Home:WebCalendarRefresh=06:00:00", "--Home:WebCalendarLate=01:00:00");
        using var alex = await foyer.ApiAsync("parent");
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File([.. Enumerable.Range(0, 501).Select(i => Event("n" + i, i % 20))]));
        Assert.Contains("too much in that calendar", (await AddAsync(alex, status: 400)).ToString(), StringComparison.Ordinal);
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2, "DESCRIPTION:" + new string('x', 1 << 20) + "\r\n")));
        Assert.Contains("too big", (await AddAsync(alex, status: 400)).ToString(), StringComparison.Ordinal);
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2)));
        await AddAsync(alex);
        foyer.Outside.Calendars["/other.ics"] = (HttpStatusCode.OK, File(Event("Choir", 3)));
        Assert.Contains("You have 1 calendar from the web", (await AddAsync(alex, "https://calendars.example/other.ics", status: 400)).ToString(), StringComparison.Ordinal);

        // Read every six hours, it isn't due after five, and isn't said to be behind until twelve and a bit, though "after an hour" was said.
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        async Task AgoAsync(double hours)
        {
            await using var ago = data.CreateCommand(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"UPDATE home.calendars SET read_at = now() - interval '{hours} hours'"));
            await ago.ExecuteNonQueryAsync(Ct);
        }

        async Task<double> HoursAsync()
        {
            await using var read = data.CreateCommand("SELECT extract(epoch FROM now() - read_at)::float8 / 3600 FROM home.calendars");
            return (double)(await read.ExecuteScalarAsync(Ct))!;
        }

        // Started long ago: what was read before this began is always due.
        var watch = new WebCalendarWatch(foyer.Front.Services.GetRequiredService<IServiceScopeFactory>(), foyer.Front.Services.GetRequiredService<ISettings>(), TimeProvider.System, new CalendarReach(new DaysAgo()), Microsoft.Extensions.Logging.Abstractions.NullLogger<WebCalendarWatch>.Instance);
        await AgoAsync(5);
        await watch.RoundAsync(Ct);
        Assert.InRange(await HoursAsync(), 4.9, 5.1);
        async Task<bool> IsBehindAsync() => (await alex.GetFromJsonAsync<JsonElement>(Range, Ct)).TryGetProperty("behind", out var behind) && behind.GetArrayLength() > 0;
        Assert.False(await IsBehindAsync());
        await AgoAsync(13);
        Assert.True(await IsBehindAsync());
        await watch.RoundAsync(Ct);
        Assert.InRange(await HoursAsync(), -0.1, 0.1);
    }

    private sealed class DaysAgo : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(-2);
    }

    [Fact]
    public async Task Disconnecting_Microsoft_leaves_them_and_reading_Microsofts_does_too()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2)));
        foyer.Outside.Graph.Add(("me/calendars?", """{"value":[{"id":"main","name":"Calendar","isDefaultCalendar":true}]}"""));
        var added = await ConnectionTests.PostAsync(alex, "/calendar/add", ("address", Address), ("name", ""), ("sharing", "3"));
        Assert.Contains("added=", added.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("done=connected", (await alex.GetAsync(await ConnectionTests.AgreeAsync(alex), Ct)).Headers.Location!.OriginalString, StringComparison.Ordinal);
        var page = await alex.GetStringAsync("/calendar?view=list", Ct) + await alex.GetStringAsync("/calendar/calendars", Ct);
        Assert.All(["Sports day", "Hill School", ">Calendar<"], s => Assert.Contains(s, page, StringComparison.Ordinal));
        await ConnectionTests.PostAsync(alex, "/connections/disconnect", ("id", "microsoft-365"));
        Assert.Contains("Sports day", await alex.GetStringAsync("/calendar", Ct), StringComparison.Ordinal);
        // What's refused isn't sent back in an address.
        var refused = await ConnectionTests.PostAsync(alex, "/calendar/add", ("address", "https://calendars.example/none-5ecret"), ("name", ""), ("sharing", "3"));
        Assert.StartsWith("/calendar/calendars?refused=", refused.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.DoesNotContain("5ecret", refused.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Someone_no_longer_let_in_has_theirs_taken_away()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await using (var scope = foyer.Front.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Host.Data.HomeDbContext>();
            var robin = new Host.Data.PersonEntity { Id = Guid.NewGuid(), Name = "Robin", NameKey = "robin", Role = 1, Colour = 1, Subject = "norole-robin", CreatedAt = DateTimeOffset.UtcNow };
            db.People.Add(robin);
            await db.SaveChangesAsync(Ct);
            foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2)));
            await scope.ServiceProvider.GetRequiredService<Host.Calendar.WebCalendars>().AddAsync(robin.Id, Address, "", 3, Ct);
        }

        Assert.Equal(["Sports day"], await TitlesAsync(alex));
        await foyer.SignInAsync("norole-robin");
        Assert.Empty(await TitlesAsync(alex));
    }

    /// <summary>A trace holds the address of whatever is asked, but not of these.</summary>
    [Fact]
    public async Task Its_address_is_in_no_trace()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var traced = foyer.Front.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenTelemetry.Instrumentation.Http.HttpClientTraceInstrumentationOptions>>().CurrentValue.FilterHttpRequestMessage!;
        using var usual = new HttpRequestMessage(HttpMethod.Get, "https://calendars.example/");
        Assert.True(traced(usual));
        using var alex = await foyer.ApiAsync("parent");
        foyer.Outside.Calendars[Path] = (HttpStatusCode.OK, File(Event("Sports day", 2)));
        await AddAsync(alex);
        Assert.False(traced(foyer.Outside.CalendarAsked!));
    }

    private sealed class Listener : ILoggerProvider, ILogger
    {
        public ConcurrentBag<string> Said { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Said.Add($"{formatter(state, exception)} {exception}");
    }
}
