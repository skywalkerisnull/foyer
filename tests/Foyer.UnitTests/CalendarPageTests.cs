using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Calendar;
using Foyer.Host.Components;
using Foyer.Tests;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>What the month and the week say, to eyes and to a screen reader. With FOYER_LOOK set to a folder, each is written there as a page to look at.</summary>
public sealed class CalendarPageTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateOnly December = new(2026, 12, 1), Busiest = new(2026, 12, 23);
    private static readonly DateTimeOffset At = new(2026, 12, 23, 1, 10, 0, TimeSpan.Zero);
    private static readonly ModuleInfo Mise = new("mise", "Mise", "", "mise", "var(--t-mise)", [], []), Potager = new("potager", "Potager", "", "potager", "#b9d977", [], []);

    private static CalendarLook Look(CalendarViews view, DateOnly first, DateOnly day, bool whole = false, DayOfWeek starts = DayOfWeek.Monday, bool bins = false)
    {
        var (from, to) = CalendarLook.DaysOf(view, first, starts);
        var on = Family.Entries(December, Busiest, Brisbane).Select(e => CalendarLook.Place(e, 0, Brisbane, e.Part switch { "mise" => Mise, "potager" => Potager, _ => null }, e.PersonId.Length > 0 ? int.Parse(e.PersonId) + 1 : 1))
            .Where(s => s.At.First <= to && s.At.Last >= from).Select((s, i) => s with { At = s.At with { Id = i } }).ToList();
        return new(view, first, day, TimeZoneInfo.ConvertTime(At, Brisbane).DateTime, starts, whole, Brisbane, on) { Bins = bins ? [.. Enumerable.Range(0, 6).Select(n => Bins(new DateOnly(2026, 11, 30).AddDays(n * 7), n % 2 == 0)).Where(s => s.At.First >= from && s.At.First <= to)] : [] };
    }

    private static Shown Bins(DateOnly day, bool green)
    {
        var key = CalendarLook.Key(day);
        var other = green ? new Foyer.Contracts.Home.V1.CalendarBin { Name = "Green", Lid = "#27b981" } : new() { Name = "Yellow", Lid = "#f2be22", Body = "#2b2e30" };
        var entry = new Foyer.Contracts.Home.V1.CalendarEntry { FirstDay = key, LastDay = key, Title = "Bins collected", Detail = $"Red and {other.Name.ToLowerInvariant()}. Out Sunday night", Part = "mise", Path = "/mise/bins" };
        entry.Bins.Add(new Foyer.Contracts.Home.V1.CalendarBin { Name = "Red", Lid = "#d5224f" });
        entry.Bins.Add(other);
        return CalendarLook.Place(entry, 0, Brisbane, Mise, 1);
    }

    private static async Task<string> DrawAsync(CalendarLook look, string? name = null)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        async Task<string> Of<T>(Dictionary<string, object?> with) where T : IComponent => await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(with))).ToHtmlString());
        var page = await (look.View == CalendarViews.Month ? Of<CalendarMonth>(new() { ["Of"] = look }) : Of<CalendarWeek>(new() { ["Of"] = look, ["At"] = At })) + await Of<CalendarDetails>(new() { ["Of"] = look });
        if (Environment.GetEnvironmentVariable("FOYER_LOOK") is { Length: > 0 } folder && name is not null)
        {
            var css = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Foyer.Host/assets/css/foyer.css"));
            var top = $"""<div class="head"><h1>{look.Period}</h1></div><div class="ways"><nav class="views">{string.Concat(Enum.GetValues<CalendarViews>().Select(v => $"<a href=\"#\"{(v == look.View ? " aria-current=page" : "")}>{v}</a>"))}</nav><nav class="btns"><a class="btn">Previous</a><a class="btn">Today</a><a class="btn">Next</a></nav></div>""";
            foreach (var theme in new[] { "light", "dark" })
            {
                await File.WriteAllTextAsync(Path.Combine(folder, $"{name}-{theme}.html"), $"""<!DOCTYPE html><html lang="en-AU" data-theme="{theme}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><link rel="stylesheet" href="file://{css}"></head><body>{await Of<IconSprite>([])}<div class="app" id="app"><main id="main"><div class="wrap" id="cal">{top}{page}</div></main></div></body></html>""", TestContext.Current.CancellationToken);
            }
        }

        return page;
    }

    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();
    private static string Cell(string page, string day) => Regex.Match(page, $"""<td[^>]*>(?:(?!</td>).)*id="p-{day}".*?</td>""", RegexOptions.Singleline).Value;

    [Fact]
    public async Task A_month_is_a_table_with_every_day_said_whole()
    {
        var page = await DrawAsync(Look(CalendarViews.Month, December, Busiest), "month");
        Assert.Equal(7, Regex.Count(page, "<th scope=\"col\">"));
        Assert.Contains("<span class=\"unseen\">Monday</span></th>", page);
        Assert.Equal(35, Regex.Count(page, "<td"));
        Assert.Contains("Today, Wednesday 23 December, 8 things on", page);
        Assert.Contains("aria-current=\"true\"", Cell(page, "2026-12-23"));
        Assert.Contains("class=\"dim past\"", Cell(page, "2026-11-30"));
        // Three lines, and the rest by a link to that day.
        Assert.Contains("+5 more on Wednesday 23 December", Plain(Cell(page, "2026-12-23")));
        // The day itself has all of them, where they are and whose, but no more of Kim's than that she's busy.
        var day = Plain(page[page.IndexOf("<section id=\"day\"", StringComparison.Ordinal)..page.IndexOf("popover role", StringComparison.Ordinal)]);
        foreach (var on in new[] { "Sam's birthday", "9:00 am to 10:30 am · Robin · Room 4", "Parent interview", "Busy 9:45 am to 11:45 am · Kim", "Pick up the cake", "Party", "Dinner", "Garden" }) Assert.Contains(on, day);
        // A bar is once in each week it's in, and said on its other days.
        Assert.Contains("--span:4", Cell(page, "2026-12-03"));
        Assert.Contains("Camping by the lake, still on", Plain(Cell(page, "2026-12-05")));
        Assert.Contains("Thursday 3 December to Sunday 6 December", Plain(Cell(page, "2026-12-03")));
        Assert.Contains("on all before", Cell(page, "2026-12-14"));
    }

    [Fact]
    public async Task Days_gone_by_are_grey_and_today_is_not()
    {
        var month = await DrawAsync(Look(CalendarViews.Month, December, Busiest));
        Assert.Equal(23, Regex.Count(month, "<td class=\"[^\"]*past"));
        Assert.Contains("past", Regex.Match(Cell(month, "2026-12-22"), "<td[^>]*>").Value);
        Assert.DoesNotContain("past", Regex.Match(Cell(month, "2026-12-23"), "<td[^>]*>").Value);
        Assert.DoesNotContain("past", Regex.Match(Cell(month, "2027-01-01"), "<td[^>]*>").Value);
        // Monday and Tuesday of the busiest week, by the hour and on a phone's strip.
        var week = await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 21), Busiest));
        foreach (var of in new[] { "pick", "col" }) Assert.Equal(2, Regex.Count(week, $"class=\"{of}[^\"]* past"));
    }

    [Fact]
    public async Task Bins_are_beside_the_date_and_take_no_line()
    {
        var page = await DrawAsync(Look(CalendarViews.Month, December, new(2026, 12, 21), bins: true), "month-bins");
        var without = await DrawAsync(Look(CalendarViews.Month, December, new(2026, 12, 21)));
        // The same lines with them as without.
        Assert.Equal(Regex.Count(without, "class=\"ln\""), Regex.Count(page, "class=\"ln\""));
        Assert.Equal(Regex.Count(without, "<i style"), Regex.Count(page, "<i style"));
        var cell = Cell(page, "2026-12-21");
        Assert.Contains("bins", cell.ToLowerInvariant());
        Assert.Contains("Bins collected: Red and yellow. Out Sunday night", Plain(cell));
        // A name for each, for eyes and for a screen reader; and the lid's colour, with a body of its own or the usual.
        Assert.Contains("<title>Red bin</title>", cell);
        var wide = cell[cell.IndexOf("class=\"lines\"", StringComparison.Ordinal)..];
        Assert.Contains("class=\"edge usual\"", wide);
        // One near black has an outline that shows on a dark page.
        Assert.Matches("class=\"edge deep\"[^>]*fill=\"#2b2e30\"", wide);
        // On a phone each is all in its lid's colour.
        var phone = cell[..cell.IndexOf("class=\"lines\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("usual", phone);
        Assert.Equal(1, Regex.Count(phone, "fill=\"#f2be22\""));
        // Nothing round red, which isn't dark.
        Assert.DoesNotMatch("class=\"[^\"]*deep\"[^>]*fill=\"#d5224f\"", page);
        // And plain: an outline and a wheel blur what's 13 pixels wide.
        Assert.DoesNotContain("class=\"edge", phone);
        Assert.DoesNotContain("wheel", phone);
        // The day opened has them whole, with words.
        var day = page[page.IndexOf("<section id=\"day\"", StringComparison.Ordinal)..];
        Assert.Contains("Bins collected Red and yellow. Out Sunday night", Plain(day));
        Assert.DoesNotContain("Nothing on", Plain(day));
        Assert.DoesNotContain("class=\"bins\"", Cell(page, "2026-12-23").Replace("<span class=\"bins\" aria-hidden=\"true\"></span>", ""));

        var week = await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 21), new(2026, 12, 21), bins: true), "week-bins");
        Assert.Contains("class=\"bins\" href=\"/mise/bins\"", week);
        Assert.Contains("class=\"bins-line\" href=\"/mise/bins\"", week);
    }

    [Theory]
    [InlineData(DayOfWeek.Saturday, "Saturday", "2026-11-28", 35)]
    [InlineData(DayOfWeek.Wednesday, "Wednesday", "2026-11-25", 42)]
    public async Task A_month_follows_the_day_weeks_start_on(DayOfWeek starts, string heading, string first, int days)
    {
        var page = await DrawAsync(Look(CalendarViews.Month, December, Busiest, starts: starts));
        Assert.Contains(heading, Plain(Regex.Match(page, "<th scope.*?</th>").Value));
        Assert.Equal(first, Regex.Match(page, "id=\"p-([^\"]+)\"").Groups[1].Value);
        Assert.Equal(days, Regex.Count(page, "<td"));
    }

    [Fact]
    public async Task Days_that_arent_read_say_so_and_never_look_free()
    {
        var page = await DrawAsync(Look(CalendarViews.Month, new(2027, 6, 1), new(2027, 6, 8)), "far");
        Assert.Contains("Tuesday 8 June, appointments not read", page);
        Assert.DoesNotContain("nothing on", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Appointments are read from 9 November to 23 March.", page);
        Assert.Contains("Appointments aren't read this far away.", WebUtility.HtmlDecode(page));
        var week = await DrawAsync(Look(CalendarViews.Week, new(2027, 6, 7), new(2027, 6, 8)));
        Assert.Contains("appointments not read", week);
        Assert.DoesNotContain("nothing on", week, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_week_has_a_strip_seven_days_and_now()
    {
        var page = await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 21), Busiest), "week");
        Assert.Equal(7, Regex.Count(page, "class=\"pick"));
        Assert.Equal(7, Regex.Count(page, "class=\"col"));
        Assert.Contains("aria-label=\"Today, Wednesday 23 December\"", page);
        // Ten past eleven, from seven.
        Assert.Contains("style=\"top:250px\" data-now=\"250\"", page);
        // Two things and a third overlap: each has its place across.
        Assert.Contains("top:120px;height:90px;left:0%;width:33.333%", page);
        Assert.Contains("left:66.667%", page);
        Assert.Contains("Show all 24 hours", page);
        await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 14), new(2026, 12, 19)), "week-late");
        var all = await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 21), Busiest, whole: true), "week-all");
        Assert.Contains("--tall:1440px", all);
        Assert.Contains("Show only the hours in use", all);
    }

    [Fact]
    public async Task Each_goes_where_it_did_and_a_calendars_own_opens_its_details()
    {
        foreach (var view in new[] { CalendarViews.Month, CalendarViews.Week })
        {
            var look = Look(view, CalendarLook.FirstOf(view, Busiest, DayOfWeek.Monday), Busiest);
            var page = await DrawAsync(look);
            var opens = Regex.Matches(page, "popovertarget=\"(e-\\d+)\">").Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.NotEmpty(opens);
            Assert.All(opens, id => Assert.Contains($"id=\"{id}\" popover", page));
            // A part's leads to its page and has no details.
            Assert.Equal(look.On.Count(o => o.Part is null), Regex.Count(page, " popover role"));
            var busy = Regex.Matches(page, "<div class=\"pop one\".*?</div>", RegexOptions.Singleline).Select(m => Plain(m.Value)).First(t => t.StartsWith("Busy", StringComparison.Ordinal));
            Assert.Equal(view == CalendarViews.Week ? "Busy Who Kim When Wednesday 23 December, 9:45 am to 11:45 am Close" : "Busy Who Kim When Thursday 10 December, 9:00 am to 4:00 pm Close", busy);
        }
    }

    /// <summary>Empty days, when a part didn't answer or a calendar's copy doesn't reach them, on the grid, in the day chosen and on a phone's week.</summary>
    [Fact]
    public async Task An_empty_day_isnt_free_when_something_wasnt_read()
    {
        var all = Enumerable.Range(0, 60).Select(new DateOnly(2026, 11, 20).AddDays).ToHashSet();
        foreach (var view in new[] { CalendarViews.Month, CalendarViews.Week })
        {
            var look = Look(view, CalendarLook.FirstOf(view, Busiest, DayOfWeek.Monday), Busiest) with { On = [] };
            Assert.Contains("Nothing on.", Plain(await DrawAsync(look)));
            var unsure = Plain(await DrawAsync(look with { Unsure = all }));
            Assert.Contains("Today, Wednesday 23 December, nothing on that could be read", unsure);
            Assert.Contains("Nothing on that could be read.", unsure);
            Assert.DoesNotMatch("(?i)nothing on(?! that could be read)", unsure);
        }
    }

    /// <summary>Choosing a day asks for that day and no more, on a month; a week has all of its days already.</summary>
    [Fact]
    public async Task Choosing_a_day_reads_only_that_day()
    {
        var month = await DrawAsync(Look(CalendarViews.Month, December, Busiest));
        Assert.All(Regex.Matches(month, "hx-get=\"([^\"]+)\"").Select(m => m.Groups[1].Value), a => Assert.Matches(@"^/calendar/day\?day=\d{4}-\d\d-\d\d$", a));
        Assert.Contains("hx-get=\"/calendar/day?day=2026-12-24\"", Cell(month, "2026-12-24"));
        // The shell picks #app out of every answer, which a piece doesn't have.
        Assert.Contains("hx-target=\"#day-on\" hx-select=\"unset\"", month);
        // Without a script it's the page with that day.
        Assert.Contains("href=\"/calendar?view=month&amp;first=2026-12-01&amp;day=2026-12-24\"", Cell(month, "2026-12-24"));
        Assert.Contains("<h2 id=\"day-name\" aria-live=\"polite\">Today, Wednesday 23 December</h2>", month);
        var week = await DrawAsync(Look(CalendarViews.Week, new(2026, 12, 21), Busiest));
        Assert.DoesNotContain("hx-get", Regex.Match(week, "<nav class=\"strip\".*?</nav>", RegexOptions.Singleline).Value);
        Assert.Equal(7, Regex.Count(week, "class=\"its-on"));
        Assert.Contains("data-name=\"Thursday 24 December\"", WebUtility.HtmlDecode(week).Replace("Tomorrow, ", ""));
    }

    /// <summary>Its styles have plain names, like .now and .col, which other pages have too: a switch in Settings, a column of Home.</summary>
    [Fact]
    public void The_calendars_styles_reach_only_the_calendar()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Foyer.Host/assets/css/foyer.css"));
        var mine = Regex.Replace(css[css.IndexOf("/* The calendar (", StringComparison.Ordinal)..], @"/\*.*?\*/", "", RegexOptions.Singleline);
        var (depth, start, inside) = (0, 0, new List<string>());
        for (var i = 0; i < mine.Length; i++)
        {
            if (mine[i] == '{' && depth++ == 0) inside.Add(mine[start..i].Trim() is ['@', 'm', ..] media ? media + mine[i..(mine.IndexOf('{', i + 1) + 1)] : mine[start..i].Trim());
            if (mine[i] == '}' && --depth == 0) start = i + 1;
        }

        Assert.Equal(0, depth);
        Assert.NotEmpty(inside);
        Assert.All(inside, rule => Assert.Contains("@scope (main:not([data-own]) #cal)", rule));
    }

    /// <summary>Words over each person's colour, and over the tint of it, in both themes.</summary>
    [Fact]
    public void Words_on_every_persons_colour_can_be_read()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Foyer.Host/assets/css/foyer.css"));
        foreach (var dark in new[] { false, true })
        {
            double[] Token(string name)
            {
                var hex = Regex.Match(css, $@"--{name}:light-dark\((#\w+),(#\w+)\)").Groups[dark ? 2 : 1].Value[1..];
                if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
                return [.. Enumerable.Range(0, 3).Select(i => Convert.ToInt32(hex.Substring(i * 2, 2), 16) / 255.0)];
            }

            static double Light(double[] c) => c.Select(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).Zip([0.2126, 0.7152, 0.0722], (v, w) => v * w).Sum();
            static double Contrast(double[] a, double[] b) => (Math.Max(Light(a), Light(b)) + 0.05) / (Math.Min(Light(a), Light(b)) + 0.05);
            for (var p = 1; p <= 5; p++)
            {
                var (colour, surface) = (Token($"p{p}"), Token("surface"));
                Assert.True(Contrast(colour, Token("on-p")) >= 4.5, $"p{p}, dark: {dark}");
                Assert.True(Contrast([.. colour.Zip(surface, (c, s) => c * 0.2 + s * 0.8)], Token("ink")) >= 4.5, $"p{p} tint, dark: {dark}");
            }
        }
    }

    /// <summary>Two of the same would send a tap, a label or the keyboard's place to the wrong one.</summary>
    [Fact]
    public async Task No_two_things_have_the_same_id()
    {
        foreach (var view in new[] { CalendarViews.Month, CalendarViews.Week })
        {
            var ids = Regex.Matches(await DrawAsync(Look(view, CalendarLook.FirstOf(view, Busiest, DayOfWeek.Monday), Busiest)), " id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(ids.Distinct(), ids);
        }
    }
}
