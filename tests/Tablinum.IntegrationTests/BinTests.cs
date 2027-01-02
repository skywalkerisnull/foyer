using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tablinum.Bins;
using Tablinum.Data;
using Tablinum.Infrastructure;
using Tablinum.Upkeep;

namespace Tablinum.IntegrationTests;

/// <summary>A made-up home's bins: through the API, on their pages without JavaScript, on phones and round the rest of Foyer.</summary>
public class BinTests(Services services)
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    private static Task<Arrangement> StartAsync(Services services, bool split, params string[] settings) =>
        Arrangement.StartAsync(services, split, ["tablinum"], () => [new TablinumModule()], null, [.. settings.Select(s => "--Tablinum:" + s)]);

    private static string Weekday(int days) => "BIN_WEEKDAY_" + House.Today.AddDays(days).DayOfWeek.ToString().ToUpperInvariant();

    /// <summary>Collected first in so many days, and every so many weeks from then.</summary>
    private static async Task<string> BinAsync(HttpClient api, string name, string lid, int days = 1, int weeks = 1, bool garden = false, bool ifFull = false, int count = 1) =>
        (await api.PostItAsync("bins", new { name, lid, count, holds = "", gardenWaste = garden, onlyIfFull = ifFull, yes = new[] { "Boxes" }, no = new[] { "Glass" }, schedule = new { every = new { weeks, known = House.In(days), day = Weekday(days) } } })).Id();

    private static async Task<string[]> DaysAsync(HttpClient api, int first = 0, int last = 21) =>
        [.. (await api.GetItAsync($"bin-days?firstDay={House.In(first)}&lastDay={House.In(last)}")).All("days").Select(d => $"{d.Say("day")} {d.Say("names")}{(d.Say("ifFull") is { Length: > 0 } full ? $" ({full})" : "")}")];

    [Theory, MemberData(nameof(Both))]
    public async Task Which_bins_when_and_what_a_changed_day_does(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        var red = await BinAsync(adult, "Red", "#D5224F");
        await BinAsync(adult, "Yellow", "#f2be22", weeks: 2, count: 2);
        await BinAsync(adult, "Green", "#27b981", 8, 2, garden: true, ifFull: true);
        Assert.Equal([$"{House.In(1)} Red and 2 yellow", $"{House.In(8)} Red (Green)", $"{House.In(15)} Red and 2 yellow"], await DaysAsync(adult));
        var one = (await adult.GetItAsync("bins")).All("bins").Single(b => b.Id() == red);
        Assert.Equal(("#d5224f", House.In(1)), (one.Say("lid"), one.Say("nextOn")));

        // One collection moves, and no other.
        await adult.PostItAsync($"bin-days/{House.In(1)}:move", new { toDay = House.In(2) });
        Assert.Equal([$"{House.In(2)} Red and 2 yellow", $"{House.In(8)} Red (Green)", $"{House.In(15)} Red and 2 yellow"], await DaysAsync(adult));
        await adult.PostItAsync($"bin-days/{House.In(2)}:restore", new { });
        await adult.PostItAsync($"bin-days/{House.In(8)}:move", new { binId = red });
        Assert.Equal([$"{House.In(1)} Red and 2 yellow", $"{House.In(8)}  (Green)", $"{House.In(15)} Red and 2 yellow"], await DaysAsync(adult));
        Assert.Equal("Red", Assert.Single((await adult.GetItAsync("bin-days")).All("off")).Say("names"));
        await adult.PostItAsync($"bin-days/{House.In(8)}:restore", new { });
        Assert.Equal("No bins are collected then.", (await adult.PostItAsync($"bin-days/{House.In(3)}:move", new { toDay = House.In(4) }, 400)).Wrong("day"));
        Assert.NotEqual("", (await adult.PostItAsync($"bin-days/{House.In(1)}:move", new { toDay = House.In(40) }, 400)).Wrong("toDay"));

        // Away, then back.
        await adult.PostItAsync("bins:pause", new { fromDay = House.In(5), untilDay = House.In(10) });
        Assert.Equal([$"{House.In(1)} Red and 2 yellow", $"{House.In(15)} Red and 2 yellow"], await DaysAsync(adult));
        await adult.PostItAsync("bins:resume", new { });
        Assert.Equal(3, (await DaysAsync(adult)).Length);
        // Where holidays change nothing, saying one is, is refused in words.
        Assert.StartsWith("Bins are collected as usual", (await adult.PostItAsync($"bin-days/{House.In(1)}:holiday", new { }, 400)).Wrong("day"));

        await adult.DeleteItAsync($"bins/{red}");
        Assert.Equal([$"{House.In(1)} 2 yellow", $"{House.In(8)}  (Green)", $"{House.In(15)} 2 yellow"], await DaysAsync(adult));
    }

    [Fact]
    public async Task What_makes_no_sense_is_refused_by_field()
    {
        await using var foyer = await StartAsync(services, false);
        using var adult = await foyer.ApiAsync("parent");
        var wrong = await adult.PostItAsync("bins", new { name = "", lid = "red", count = 10 }, 400);
        Assert.All(["name", "lid", "count"], f => Assert.NotEqual("", wrong.Wrong(f)));
        Assert.NotEqual("", (await adult.PostItAsync("bins", new { name = "Red", lid = "#d5224f", count = 1, schedule = new { every = new { weeks = 2 } } }, 400)).Wrong("known"));
        // Looked at, nothing is kept.
        var said = await adult.PostItAsync("bins:preview", new { bins = new[] { new { name = "Red", lid = "#d5224f", count = 1, schedule = new { every = new { weeks = 2, known = House.In(-7), day = Weekday(0) } } } } });
        Assert.Equal(3, said.All("days").Length);
        Assert.Empty((await adult.GetItAsync("bins")).All("bins"));
    }

    [Theory, MemberData(nameof(Both))]
    [Setting("tablinum.bins_holidays")]
    public async Task A_day_said_to_be_a_holiday_puts_it_off(bool split)
    {
        await using var foyer = await StartAsync(services, split, "BinsHolidays=later");
        using var adult = await foyer.ApiAsync("parent");
        await BinAsync(adult, "Red", "#d5224f");
        await adult.PostItAsync($"bin-days/{House.In(1)}:holiday", new { });
        Assert.Equal([$"{House.In(2)} Red", $"{House.In(8)} Red"], await DaysAsync(adult, last: 10));
        await adult.PostItAsync($"bin-days/{House.In(1)}:holiday", new { undo = true });
        Assert.Equal([$"{House.In(1)} Red", $"{House.In(8)} Red"], await DaysAsync(adult, last: 10));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_child_puts_them_out_and_changes_nothing_else(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        await child.MeAsync();
        var red = await BinAsync(adult, "Red", "#d5224f");
        await child.PostItAsync($"bin-days/{House.In(1)}:out", new { });
        // Pressed twice, by two: the first is thanked.
        var by = (await adult.GetItAsync("bin-days")).All("days")[0].Say("outBy");
        await adult.PostItAsync($"bin-days/{House.In(1)}:out", new { });
        var day = (await adult.GetItAsync("bin-days")).All("days")[0];
        Assert.Equal(("True", by), (day.Say("out"), day.Say("outBy")));
        Assert.NotEqual("", by);
        // Not before the day, and not of a day with none.
        await child.PostItAsync($"bin-days/{House.In(1)}:in", new { }, 400);
        await child.PostItAsync($"bin-days/{House.In(3)}:out", new { }, 400);
        foreach (var path in (string[])["bins", $"bin-days/{House.In(1)}:move", $"bin-days/{House.In(1)}:restore", $"bin-days/{House.In(1)}:holiday", "bins:pause", "bins:resume", "bins:preview"]) await child.PostItAsync(path, new { }, 403);
        await child.PutItAsync($"bins/{red}", new { name = "Mine" }, 403);
        await child.PutItAsync("bin-turns", new { personIds = Array.Empty<string>() }, 403);
        await child.DeleteItAsync($"bins/{red}", 403);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Set_up_and_changed_without_javascript(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("/tablinum/bins/setup", await alex.GetStringAsync("/tablinum/bins", Ct));
        Assert.DoesNotContain("/tablinum/bins/setup", await robin.GetStringAsync("/tablinum/bins", Ct));
        foreach (var page in (string[])["setup", "new", $"days/{House.In(1)}"]) Assert.StartsWith("/denied", (await robin.GetAsync("/tablinum/bins/" + page, Ct)).Headers.Location!.PathAndQuery);

        // "Red and yellow went out last time": the green is the week after. The weeks are shown before they're kept.
        var form = await alex.FormAsync("/tablinum/bins/setup", f => f.QuerySelector("[name='Form.When']") is not null);
        form["Form.When"] = House.In(-6);
        form["Form.Day"] = House.Today.AddDays(1).DayOfWeek.ToString();
        var shown = await form.PostAsync();
        shown.Is(HttpStatusCode.OK);
        Assert.Empty((await adult.GetItAsync("bins")).All("bins"));
        form = await form.AgainAsync(shown, "Form.When");
        Assert.Contains("The next six weeks", form.Words);
        (await form.PostAsync()).Is(HttpStatusCode.Redirect);
        // The same form again keeps nothing twice.
        (await form.PostAsync()).Is(HttpStatusCode.Redirect);
        var bins = (await adult.GetItAsync("bins")).All("bins");
        Assert.Equal(["Red", "Yellow", "Green"], bins.Select(b => b.Say("name")));
        var days = await DaysAsync(adult, last: 10);
        Assert.Equal(2, days.Length);
        Assert.All(days, d => Assert.Contains("Red", d));
        Assert.NotEqual(days[0][11..], days[1][11..]);

        // A new name is saved at once; new days are shown first.
        var red = bins[0].Id();
        var edit = await alex.FormAsync($"/tablinum/bins/{red}", f => f.QuerySelector("[name='Form.Name']") is not null);
        edit["Form.Name"] = "Rubbish";
        (await edit.PostAsync()).Is(HttpStatusCode.Redirect);
        edit = await alex.FormAsync($"/tablinum/bins/{red}", f => f.QuerySelector("[name='Form.Name']") is not null);
        edit["Form.Weeks"] = "3";
        edit["Form.Known"] = House.In(1);
        shown = await edit.PostAsync();
        shown.Is(HttpStatusCode.OK);
        edit = await edit.AgainAsync(shown, "Form.Name");
        Assert.Contains("Save if they're right", edit.Words);
        (await edit.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.Equal(["Rubbish"], (await adult.GetItAsync("bins")).All("bins").Where(b => b.GetProperty("schedule").GetProperty("every").Say("weeks") == "3").Select(b => b.Say("name")));
        // Opened before that, it's out of date and says so.
        var old = await alex.FormAsync($"/tablinum/bins/{red}", f => f.QuerySelector("[name='Form.Name']") is not null);
        await adult.PutItAsync($"bins/{red}", new { name = "Red", lid = "#d5224f", count = 1, schedule = new { every = new { weeks = 1, day = Weekday(1) } }, revision = old["Form.Revision"] });
        (await old.PostAsync()).Is(HttpStatusCode.OK);

        // Out with one press, by a child, and taken back.
        await robin.SendFormAsync("/tablinum/bins", "/tablinum/bins/out", ("day", House.In(1)));
        var page1 = await alex.GetStringAsync("/tablinum/bins", Ct);
        // Nothing on it is called the same as another thing on it.
        var ids = System.Text.RegularExpressions.Regex.Matches(page1, " id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Distinct(), ids);
        Assert.Contains("They're out, thanks to", WebUtility.HtmlDecode(page1));
        await robin.SendFormAsync("/tablinum/bins", "/tablinum/bins/out", ("day", House.In(1)), ("undo", "true"));
        Assert.Contains("Bins are out", await alex.GetStringAsync("/tablinum/bins", Ct));
        // A press that can't be is said on the page.
        var no = await robin.SendFormAsync("/tablinum/bins", "/tablinum/bins/out", ("day", House.In(4)));
        Assert.Contains("No bins are collected then.", await robin.GetStringAsync(no.Headers.Location!.OriginalString, Ct));

        // One collection moved on its own page, and put back.
        var move = await alex.FormAsync($"/tablinum/bins/days/{House.In(1)}", f => f.QuerySelector("[name='Form.To']") is not null);
        move["Form.To"] = House.In(2);
        (await move.PostAsync()).Is(HttpStatusCode.Redirect);
        Assert.StartsWith(House.In(2), (await DaysAsync(adult))[0]);
        Assert.Contains("Moved from", await alex.GetStringAsync("/tablinum/bins", Ct));
        await alex.SendFormAsync($"/tablinum/bins/days/{House.In(2)}", $"/tablinum/bins/days/{House.In(2)}/restore");
        Assert.StartsWith(House.In(1), (await DaysAsync(adult))[0]);

        // Away and turns.
        await alex.SendFormAsync("/tablinum/bins", "/tablinum/bins/pause", ("from", House.In(0)), ("until", House.In(3)));
        Assert.StartsWith(House.In(8), (await DaysAsync(adult))[0]);
        await alex.SendFormAsync("/tablinum/bins", "/tablinum/bins/resume");
        Assert.StartsWith(House.In(1), (await DaysAsync(adult))[0]);
        var me = await adult.MeAsync();
        await alex.SendFormAsync("/tablinum/bins", "/tablinum/bins/turns", ("who", me), ("now", me));
        Assert.Equal([me], (await adult.GetItAsync("bin-turns")).All("personIds").Select(p => p.ToString()));

        // Gone only with the box ticked.
        await alex.SendFormAsync($"/tablinum/bins/{red}", $"/tablinum/bins/{red}/delete");
        Assert.Equal(3, (await adult.GetItAsync("bins")).All("bins").Length);
        await alex.SendFormAsync($"/tablinum/bins/{red}", $"/tablinum/bins/{red}/delete", ("sure", "true"));
        Assert.Equal(2, (await adult.GetItAsync("bins")).All("bins").Length);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Home_the_calendar_and_around_the_house_have_them(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var alex = await foyer.SignInAsync("alex");
        Assert.DoesNotContain("/tablinum/bins\"", await alex.GetStringAsync("/", Ct));
        // Nothing about the home is anywhere, and the page says so.
        Assert.Contains("Nothing in the next week", await alex.GetStringAsync("/around", Ct));
        await BinAsync(adult, "Red", "#d5224f");
        await BinAsync(adult, "Green", "#27b981", garden: true, ifFull: true);

        var home = await alex.GetStringAsync("/", Ct);
        Assert.Contains("/tablinum/bins\"", home);
        Assert.Contains("Around the house", home);
        var entry = (await child.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={House.In(0)}&last_day={House.In(5)}", Ct)).All("entries").Single(e => e.All("bins").Length > 0);
        Assert.Equal((House.In(1), "Bins collected"), (entry.Say("firstDay"), entry.Say("title")));
        Assert.Equal(["Red #d5224f", "Green #27b981"], entry.All("bins").Select(b => $"{b.Say("name")} {b.Say("lid")}"));
        foreach (var view in (string[])["month", "week", "day"]) Assert.Contains("Bins collected", await alex.GetStringAsync($"/calendar?view={view}&day={House.In(1)}", Ct));

        var around = (await child.GetFromJsonAsync<JsonElement>("/v1/around", Ct)).All("entries");
        Assert.Equal(["AROUND_HOUSE_KIND_BINS"], around.Select(e => e.Say("kind")));
        Assert.Contains("Bins collected", await alex.GetStringAsync("/around", Ct));
        Assert.Empty((await child.GetFromJsonAsync<JsonElement>("/v1/around?mine=true", Ct)).All("entries"));
        Assert.Equal(HttpStatusCode.BadRequest, (await child.GetAsync("/v1/around?days=90", Ct)).StatusCode);

        // What a garden chore shows of them.
        Assert.Contains("next goes on", await alex.GetStringAsync("/tablinum/links/garden-waste", Ct));
        Assert.Contains("/tablinum/bins", await (await alex.SendFormAsync("/search", "/search", ("_handler", "search"), ("q", "green bin"))).Content.ReadAsStringAsync(Ct));
        // A phone keeps them for when it has no signal.
        Assert.Contains("/tablinum/_assets/js/worker.js", await alex.GetStringAsync("/sw.js", Ct));
        Assert.Contains("const PAGES = ['/tablinum/upkeep', '/tablinum/bins']", await alex.GetStringAsync("/tablinum/_assets/js/worker.js", Ct));
    }

    /// <summary>Each person's own calendar, and nothing else of theirs or anybody's.</summary>
    [Theory, MemberData(nameof(Both))]
    [Setting("tablinum.calendar_bins")]
    public async Task Someone_can_leave_the_bins_off_their_calendar(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await BinAsync(adult, "Red", "#d5224f");
        await adult.PostItAsync("jobs", new { name = "Clean the gutters", schedule = new { every = new { count = 12, unit = "UNIT_MONTHS" } }, nextDue = House.In(3) });
        (await child.PutAsJsonAsync("/v1/people/me/settings/tablinum.calendar_bins", new { value = "false" }, Ct)).EnsureSuccessStatusCode();

        async Task<string[]> OnAsync(HttpClient http) => [.. (await http.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={House.In(0)}&last_day={House.In(5)}", Ct)).All("entries").Select(e => e.Say("title")).Order(StringComparer.Ordinal)];
        Assert.Equal(["Clean the gutters"], await OnAsync(child));
        Assert.Equal(["Bins collected", "Clean the gutters"], await OnAsync(adult));
        Assert.Contains("Bins collected", (await child.GetFromJsonAsync<JsonElement>("/v1/around", Ct)).All("entries").Select(e => e.Say("title")));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Around_the_house_has_a_booked_visit_with_its_time_and_who_is_coming(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        object months = new { every = new { count = 12, unit = "UNIT_MONTHS" } };
        await adult.PostItAsync("jobs", new { name = "Pest control", schedule = months, nextDue = House.In(3), booking = new { on = House.In(2), from = "09:00", until = "11:00", tradeName = "Ant & Co" } });
        await adult.PostItAsync("jobs", new { name = "Clean the gutters", schedule = months, nextDue = House.In(-4) });
        await BinAsync(adult, "Red", "#d5224f", 2);

        var found = (await adult.GetFromJsonAsync<JsonElement>("/v1/around", Ct)).All("entries");
        // Late first, and a day's bins before its visits.
        Assert.Equal(["Clean the gutters", "Bins collected", "Pest control, booked"], found.Select(e => e.Say("title")));
        Assert.Equal(("True", "09:00", "11:00", "True"), (found[0].Say("late"), found[2].Say("start"), found[2].Say("end"), found[2].Say("booked")));
        var page = System.Text.RegularExpressions.Regex.Replace(WebUtility.HtmlDecode(await alex.GetStringAsync("/around", Ct)), "<[^>]+>", " ");
        Assert.Contains("9 am to 11 am · Ant & Co", page);
        Assert.Contains("Was ", page);
    }

    [Theory, MemberData(nameof(Both))]
    [Setting("tablinum.bins_calendar")]
    [Setting("tablinum.bins_day")]
    public async Task The_calendar_has_them_on_the_night_when_the_home_chose_that(bool split)
    {
        await using var foyer = await StartAsync(services, split, "BinsCalendar=night", $"BinsDay={House.Today.AddDays(3).DayOfWeek}");
        using var adult = await foyer.ApiAsync("parent");
        await adult.PostItAsync("bins", new { name = "Red", lid = "#d5224f", count = 1, schedule = new { every = new { weeks = 1 } } });
        var entry = (await adult.GetFromJsonAsync<JsonElement>($"/v1/calendar?first_day={House.In(0)}&last_day={House.In(5)}", Ct)).All("entries").Single(e => e.All("bins").Length > 0);
        Assert.Equal((House.In(2), "Bins out"), (entry.Say("firstDay"), entry.Say("title")));
    }

    private static async Task<int> RoundAsync(Arrangement foyer, DateTimeOffset now)
    {
        using var home = foyer.InItsHome();
        await using var scope = foyer.Of("tablinum").Services.CreateAsyncScope();
        var given = scope.ServiceProvider;
        var clock = new HomeClock(new FoyerTests.At(now), given.GetRequiredService<IZones>());
        return await new BinRound(given.GetRequiredService<TablinumDbContext>(), ActivatorUtilities.CreateInstance<BinReader>(given, clock), given.GetRequiredService<INotifier>(), clock, given.GetRequiredService<ISettings>()).RunAsync(Ct);
    }

    private static DateTimeOffset At(int days, int hour, int minute = 0) => Reminders.At(House.Today.AddDays(days), new(0, new TimeOnly(hour, minute)), Brisbane);

    [Theory, MemberData(nameof(Both))]
    public async Task Everyone_hears_the_evening_before_until_somebody_has_done_it(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var adult = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        await adult.MeAsync();
        var robin = await child.MeAsync();
        await FoyerTests.SignUpAsync(adult);
        var childs = await FoyerTests.SignUpAsync(child);
        await BinAsync(adult, "Red", "#d5224f", 2);
        await BinAsync(adult, "Green", "#27b981", 2, ifFull: true);

        Assert.Equal(0, await RoundAsync(foyer, At(1, 17, 59)));
        Assert.Equal(2, await RoundAsync(foyer, At(1, 18)));
        Assert.Equal(0, await RoundAsync(foyer, At(1, 18, 30)));
        Assert.All(foyer.Pushes.Sent, s => Assert.Equal("Bins out: red", s.Notice.Title));

        // The week after they're put out first: nobody hears. And once the truck's day has gone, nobody hears either.
        await adult.PostItAsync($"bin-days/{House.In(2)}:out", new { });
        Assert.Equal(0, await RoundAsync(foyer, At(2, 7)));
        Assert.Equal(0, await RoundAsync(foyer, At(3, 9)));

        // Somebody's turn is told to them alone. Nobody is asked to bring them in unless the home chose it.
        await adult.PutItAsync("bin-turns", new { personIds = new[] { robin } });
        Assert.Equal(0, await RoundAsync(foyer, At(2, 17)));
        var before = foyer.Pushes.Sent.Count;
        Assert.Equal(1, await RoundAsync(foyer, At(8, 18)));
        Assert.Equal([childs], foyer.Pushes.Sent.Skip(before).Select(s => s.Endpoint));
    }

    [Fact]
    [Setting("tablinum.bins_remind")]
    [Setting("tablinum.bins_bring_in")]
    public async Task Bringing_them_in_is_said_once_when_the_home_chose_it()
    {
        await using var foyer = await StartAsync(services, false, "BinsRemind=false", "BinsBringIn=true");
        using var adult = await foyer.ApiAsync("parent");
        await adult.MeAsync();
        await FoyerTests.SignUpAsync(adult);
        await BinAsync(adult, "Red", "#d5224f", 0);
        await BinAsync(adult, "Yellow", "#f2be22", 1);
        // The evening before isn't said, and bins nobody put out aren't to be brought in.
        Assert.Equal(0, await RoundAsync(foyer, At(0, 17)));
        await adult.PostItAsync($"bin-days/{House.In(0)}:out", new { });
        Assert.Equal(0, await RoundAsync(foyer, At(0, 16, 59)));
        Assert.Equal(1, await RoundAsync(foyer, At(0, 17)));
        Assert.Equal(0, await RoundAsync(foyer, At(0, 18, 30)));
        Assert.Equal("Bring the bins in", Assert.Single(foyer.Pushes.Sent).Notice.Title);
        await adult.PostItAsync($"bin-days/{House.In(0)}:in", new { });
        Assert.Equal("True", (await adult.GetItAsync("bin-days")).All("days")[0].Say("in"));
    }
}
