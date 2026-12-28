using System.Reflection;
using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>
/// The calendar as a month, a week and a list, with an invented family's busy month in it. With FOYER_SHOTS set to a folder,
/// <see cref="Pictures"/> takes each view at 390 and 1280 px, light and dark (scripts/calendar-pictures.sh).
/// </summary>
public class CalendarJourneyTests(Services services, Browser browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(10));
    private static DateOnly Month => new(Today.Year, Today.Month, 1);

    /// <summary>A part with dates and nothing else, looking like a real one.</summary>
    private sealed class Pretend(string id, string name, string colour) : IModule
    {
        public ModuleInfo Info { get; } = new(id, name, "Invented", id, colour, [new($"/{id}/plan", name, "list")], []);
        public Assembly Pages => typeof(StandIns.Alpha).Assembly;
        public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<IDates>(new Days(id));
        public void Map(IEndpointRouteBuilder routes) { }

        private sealed class Days(string id) : IDates
        {
            public string Module => id;
            public Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
                Task.FromResult<IReadOnlyList<DatedItem>>([.. Family.Dates(first, last, Today).Where(d => d.Part == id).Select(d => d.Item)]);
        }
    }

    private async Task<Arrangement> StartAsync()
    {
        var foyer = await Arrangement.StartAsync(services, false, ["mise", "potager"], () => [new Pretend("mise", "Mise", "var(--t-mise)"), new Pretend("potager", "Potager", "#b9d977")], null);
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var now = DateTimeOffset.UtcNow;
        var people = Family.People.Select((name, i) => new PersonEntity { Id = Guid.CreateVersion7(), Name = name, NameKey = name.ToLowerInvariant(), Role = 1, Colour = (short)(i + 1), CreatedAt = now }).ToList();
        db.People.AddRange(people);
        await db.SaveChangesAsync(Ct);
        // Connected, and waiting to be connected again: nothing is ever asked of Microsoft.
        db.Connections.AddRange(people.Select(p => new ConnectionEntity { Id = Guid.CreateVersion7(), Service = "microsoft-365", PersonId = p.Id, Account = p.Name, Secret = "none", State = ConnectionEntity.NeedsAgain, ConnectedAt = now }));
        var calendars = new Dictionary<string, CalendarEntity>();
        foreach (var e in Family.Events(Month, Today))
        {
            var key = $"{e.Who}:{e.Calendar}";
            if (!calendars.TryGetValue(key, out var calendar))
            {
                calendars[key] = calendar = new() { Id = Guid.CreateVersion7(), PersonId = people[e.Who].Id, SourceId = key, Name = e.Calendar ?? "Calendar", IsListed = true, Sharing = e.Who == 2 ? CalendarEntity.Busy : CalendarEntity.Full, ReadAt = now.AddMinutes(1), Address = e.Calendar is null ? null : "none" };
                db.Calendars.Add(calendar);
                await db.SaveChangesAsync(Ct);
            }

            var starts = e.At is { } at ? new DateTimeOffset(e.First.ToDateTime(at), TimeSpan.FromHours(10)).ToUniversalTime() : new DateTimeOffset(e.First.ToDateTime(default), TimeSpan.Zero);
            db.CalendarEvents.Add(new() { Id = Guid.CreateVersion7(), CalendarId = calendar.Id, StartsAt = starts, EndsAt = e.Minutes is { } m ? starts.AddMinutes(m) : new DateTimeOffset(e.Last.AddDays(1).ToDateTime(default), TimeSpan.Zero), AllDay = e.At is null, Title = e.Title, Place = e.Place });
        }

        await db.SaveChangesAsync(Ct);
        return foyer;
    }

    private async Task<IPage> SignInAsync(Arrangement foyer, BrowserNewContextOptions options)
    {
        // Brisbane, as the home is: a browser elsewhere would move every time.
        options.TimezoneId = "Australia/Brisbane";
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("robin");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd");

    [Theory, InlineData(true), InlineData(false)]
    public async Task On_a_phone_a_day_is_tapped_and_read(bool script)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { JavaScriptEnabled = script, HasTouch = true, IsMobile = true, ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("h1")).ToHaveTextAsync(Month.ToString("MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-AU")));
        // Today is chosen, with all of what's on; what's said of a day is how many.
        await Expect(page.Locator("#day-name")).ToContainTextAsync("Today, ");
        await Expect(page.Locator("#day .li")).ToHaveCountAsync(await CountAsync(Today));
        Assert.True(await page.Locator(".lines:visible").CountAsync() == 0);

        var other = Month.AddDays(1) == Today ? 9 : 2;
        var day = Month.AddDays(other - 1);
        await page.Locator($"#p-{Key(day)}").TapAsync();
        await Expect(page.Locator("#day-name")).ToContainTextAsync(day.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("en-AU")));
        await Expect(page.Locator("#day")).ToContainTextAsync("Swimming");
        await Expect(page.Locator($"#p-{Key(day)}")).ToHaveAttributeAsync("aria-current", "true");
        Assert.Contains("day=" + Key(day), page.Url);
        // The keyboard and a screen reader stay on the day pressed.
        if (script) await Expect(page.Locator($"#p-{Key(day)}")).ToBeFocusedAsync();

        // A part's leads to its page, and Back comes to the same day.
        await page.Locator("#day a", new() { HasText = "Look" }).First.ClickAsync();
        await page.WaitForURLAsync("**/mise/plan");
        await page.GoBackAsync();
        await Expect(page.Locator("#day")).ToContainTextAsync("Swimming");

        async Task<int> CountAsync(DateOnly on) => int.Parse(System.Text.RegularExpressions.Regex.Match(await page.Locator($"#p-{Key(on)} .unseen").TextContentAsync() ?? "", @"(\d+) things? on").Groups[1].Value);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task On_a_wide_screen_a_calendars_own_opens_its_details_and_more_leads_to_the_day(bool script)
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 1280, Height = 900 } });
        await page.GotoAsync(foyer.Address + "calendar");
        await page.Locator($"#m-{Key(Today)}").ClickAsync();
        await Expect(page.Locator("#day-name")).ToBeInViewportAsync();

        // By keyboard: opened, closed by Escape, and back where it was.
        var bar = page.GetByRole(AriaRole.Button).Filter(new() { HasText = "Camping by the lake" }).First;
        await bar.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var details = page.GetByRole(AriaRole.Dialog, new() { Name = "Camping by the lake" });
        await Expect(details).ToBeVisibleAsync();
        foreach (var said in new[] { "Robin", "Cedar Bay", " 3 ", " 6 " }) await Expect(details).ToContainTextAsync(said);
        await Expect(details.GetByRole(AriaRole.Button, new() { Name = "Close" })).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(details).ToBeHiddenAsync();
        await Expect(bar).ToBeFocusedAsync();
    }

    [Fact]
    public async Task The_view_is_kept_by_the_device_and_back_works()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        await page.GetByRole(AriaRole.Link, new() { Name = "Calendar", Exact = true }).ClickAsync();
        await Expect(page.Locator(".month")).ToBeVisibleAsync();
        // Its tabs are fetched ahead, the calendar as a month among them.
        await page.WaitForTimeoutAsync(2500);
        await page.GetByRole(AriaRole.Link, new() { Name = "Week", Exact = true }).ClickAsync();
        await Expect(page.Locator(".week")).ToBeVisibleAsync();
        await Expect(page.Locator(".now")).ToBeInViewportAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.Locator(".now")).ToHaveCountAsync(0);
        await page.GoBackAsync();
        await Expect(page.Locator(".now")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Today", Exact = true }).First.ClickAsync();
        await Expect(page.Locator(".hero, .head").First).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Calendar", Exact = true }).ClickAsync();
        await Expect(page.Locator(".week")).ToBeVisibleAsync();
    }

    /// <summary>The household's day, from Settings to the heading, without a restart.</summary>
    [Fact]
    public async Task Weeks_start_on_the_day_chosen_in_settings()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByRole(AriaRole.Link, new() { Name = "Change it in Settings" }).ClickAsync();
        await page.GetByLabel("Weeks start on", new() { Exact = true }).SelectOptionAsync("Saturday");
        await page.Locator("[id='home.week_starts-save']").ClickAsync();
        await Expect(page.Locator("[id='home.week_starts']")).ToContainTextAsync("Changed by robin on", new() { IgnoreCase = true });
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("thead th").First).ToContainTextAsync("Saturday");
    }

    /// <summary>Nothing is off the side, and under a finger everything is 44 px, on the busiest pages there are.</summary>
    [Fact]
    public async Task Everything_fits_and_can_be_pressed()
    {
        await using var foyer = await StartAsync();
        var wrong = new List<string>();
        foreach (var (width, touch) in new[] { (360, true), (390, true), (799, true), (820, true), (1280, false) })
        {
            var page = await SignInAsync(foyer, new() { HasTouch = touch, ViewportSize = new() { Width = width, Height = 900 } });
            foreach (var address in new[] { "view=month", "view=week", "view=week&hours=all", "view=list", $"view=month&first={Key(Month.AddMonths(8))}" })
            {
                await page.GotoAsync($"{foyer.Address}calendar?{address}");
                await page.EvaluateAsync("document.fonts.ready");
                var least = touch ? 44 : 24;
                // Not the links inside a sentence or at the end of a line of the list. Side by side at one time, blocks are as wide as there's room for.
                wrong.AddRange((await page.EvaluateAsync<string[]>("""
                    least => { const out = []; const m = document.querySelector('main');
                      for (const e of [document.documentElement, m]) if (e.scrollWidth > e.clientWidth) out.push('scrolls sideways');
                      for (const e of m.querySelectorAll('.btn,.views a,.pick,.num,.more,.on,.link')) { if (!e.checkVisibility()) continue; const r = e.getBoundingClientRect(), name = `${e.className || e.tagName} "${e.textContent.trim().slice(0, 30)}"`;
                        if (r.height < least - .5 || (r.width < least - .5 && !e.closest('.col'))) out.push(`${name} is ${Math.round(r.width)}x${Math.round(r.height)}`);
                        if (r.left < 0 || r.right > innerWidth + 1) out.push(`${name} is off the side`); }
                      return out; }
                    """, least)).Select(w => $"{width} {address}: {w}"));
            }

            await page.Context.CloseAsync();
        }

        Assert.Empty(wrong.Distinct());
    }

    /// <summary>Month, Week and List at two sizes, light and dark, whole. Only when asked: scripts/calendar-pictures.sh.</summary>
    [Fact]
    public async Task Pictures()
    {
        if (Environment.GetEnvironmentVariable("FOYER_SHOTS") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        await using var foyer = await StartAsync();
        foreach (var width in new[] { 390, 1280 })
        {
            foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
            {
                var page = await SignInAsync(foyer, new() { HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
                foreach (var view in new[] { "month", "week", "list" })
                {
                    await page.GotoAsync($"{foyer.Address}calendar?view={view}");
                    await page.EvaluateAsync("document.fonts.ready");
                    // The page scrolls inside Foyer, so it's given all the height it needs.
                    var tall = await page.EvaluateAsync<int>("() => { const m = document.querySelector('main'); return m.scrollHeight + innerHeight - m.clientHeight; }");
                    await page.SetViewportSizeAsync(width, tall);
                    await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"calendar-{view}-{width}-{scheme.ToString().ToLowerInvariant()}.png") });
                    await page.SetViewportSizeAsync(width, 900);
                }

                await page.Context.CloseAsync();
            }
        }
    }
}
