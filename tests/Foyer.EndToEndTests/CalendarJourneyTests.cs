using System.Reflection;
using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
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
        // They've signed in before: nobody is known by their name.
        var people = Family.People.Select((name, i) => new PersonEntity { Id = Guid.CreateVersion7(), Name = name, NameKey = name.ToLowerInvariant(), Role = 1, Colour = (short)(i + 1), CreatedAt = now, Subject = name.ToLowerInvariant() }).ToList();
        db.People.AddRange(people);
        var home = await db.Households.Select(h => h.Id).SingleAsync(Ct);
        db.Memberships.AddRange(people.Select(p => new MembershipEntity { HouseholdId = home, PersonId = p.Id, Kind = MembershipEntity.Adult, CreatedAt = now, UpdatedAt = now }));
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

    private async Task<IPage> SignInAsync(Arrangement foyer, BrowserNewContextOptions options, string name = "robin")
    {
        // Brisbane, as the home is: a browser elsewhere would move every time.
        options.TimezoneId = "Australia/Brisbane";
        var context = await browser.Chromium.NewContextAsync(options);
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(name);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    /// <summary>The calendar's styles have plain names. They once hid Home on a phone, a person's role on a wide screen, and made Settings unpressable.</summary>
    [Fact]
    public async Task Its_styles_leave_the_other_pages_alone()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var phone = await SignInAsync(foyer, new() { HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } }, "alex");
        await Expect(phone.Locator("main .col").GetByText("Roast chicken").First).ToBeVisibleAsync();
        Assert.Equal(0, await phone.Locator("main .col").EvaluateAllAsync<int>("all => all.filter(c => getComputedStyle(c).display === 'none').length"));

        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 1280, Height = 900 } }, "alex");
        await page.GotoAsync(foyer.Address + "settings/apps");
        var beta = page.Locator("#on-beta");
        await Expect(beta).ToBeCheckedAsync();
        // With an app fewer the page loads itself again once it's saved (foyer.js); another reload from here would meet that one half way.
        var again = new TaskCompletionSource();
        page.Load += (_, _) => again.TrySetResult();
        await beta.ClickAsync();
        await again.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await Expect(page.Locator("#on-beta")).Not.ToBeCheckedAsync();

        await page.GotoAsync(foyer.Address + "people/new");
        await Expect(page.Locator("main input[name='Form.Role']").First).ToBeVisibleAsync();
        foreach (var pick in await page.Locator("main .pick").AllAsync()) await Expect(pick).ToBeVisibleAsync();
    }

    /// <summary>One slow part holds up only the day pressed, never the month, and a week's days need nothing fetched.</summary>
    [Fact]
    public async Task Choosing_a_day_leaves_the_rest_of_the_page_alone()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar");
        var asked = new List<string>();
        page.Request += (_, r) => { if (new Uri(r.Url).AbsolutePath.StartsWith("/calendar", StringComparison.Ordinal)) lock (asked) asked.Add(new Uri(r.Url).PathAndQuery); };
        await page.EvaluateAsync("document.querySelector('.month').dataset.same = 'yes'");
        var day = Month.AddDays(Month.AddDays(1) == Today ? 8 : 1);
        await page.Locator($"#p-{Key(day)}").TapAsync();
        await Expect(page.Locator("#day-on")).ToContainTextAsync("Swimming");
        await Expect(page.Locator("td.chosen")).ToHaveCountAsync(1);
        await Expect(page.Locator(".month[data-same=yes]")).ToHaveCountAsync(1);
        Assert.Equal([$"/calendar/day?day={Key(day)}"], asked);

        // The other views go to the day chosen.
        await page.GetByRole(AriaRole.Link, new() { Name = "Week", Exact = true }).TapAsync();
        await Expect(page.Locator($"#p-{Key(day)}")).ToHaveAttributeAsync("aria-current", "true");
        lock (asked) asked.Clear();
        var next = await page.Locator(".strip .pick:not(.chosen)").First.GetAttributeAsync("data-day");
        await page.Locator($"#p-{next}").TapAsync();
        await Expect(page.Locator($".col[data-day='{next}']")).ToBeVisibleAsync();
        await Expect(page.Locator($".col[data-day='{Key(day)}']")).ToBeHiddenAsync();
        await Expect(page.Locator("#day-name")).ToHaveTextAsync(await page.Locator($".its-on[data-day='{next}']").GetAttributeAsync("data-name") ?? "");
        Assert.Contains("day=" + next, page.Url);
        Assert.Empty(asked);
    }

    /// <summary>Appointments aren't kept on a phone. Without a connection an open page stays as it is and says why a day can't be had, and one that's opened says it's offline.</summary>
    [Fact]
    public async Task Without_a_connection_the_calendar_says_so_and_nothing_of_it_is_kept()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { HasTouch = true, ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar");
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
        // Home is kept once there's a worker: then whatever would be, is.
        await page.UntilAsync("async () => !!(await (await caches.open('foyer-pages-v1')).match('/'))");
        var chosen = await page.Locator("#day-name").InnerTextAsync();
        await page.Context.SetOfflineAsync(true);
        var day = Key(Month.AddDays(Month.AddDays(1) == Today ? 8 : 1));
        await page.Locator($"#p-{day}").TapAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Can't reach Foyer");
        await Expect(page.Locator("#day-name")).ToHaveTextAsync(chosen);
        await Expect(page.Locator($"#p-{day}")).Not.ToHaveAttributeAsync("aria-current", "true");
        Assert.Equal(0, await page.EvaluateAsync<int>("async () => { let n = 0; for (const name of await caches.keys()) for (const r of await (await caches.open(name)).keys()) if (new URL(r.url).pathname.startsWith('/calendar')) n++; return n; }"));

        await page.ReloadAsync();
        await Expect(page.Locator("body")).ToContainTextAsync("offline", new() { IgnoreCase = true });
        await Expect(page.Locator("body")).Not.ToContainTextAsync("Swimming");
        // It comes back by itself.
        await page.Context.SetOfflineAsync(false);
        await Expect(page.Locator($"#p-{day}")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await page.Locator($"#p-{day}").TapAsync();
        await Expect(page.Locator("#day-on")).ToContainTextAsync("Swimming");
    }

    /// <summary>A page left open over midnight finds today again by itself, and not while details are open.</summary>
    [Fact]
    public async Task Today_moves_on_a_page_left_open()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        await page.GotoAsync(foyer.Address + "calendar");
        // As if this page were from yesterday.
        await page.EvaluateAsync("() => { const c = document.getElementById('cal'); c.dataset.until = Date.now() - 1000; c.dataset.old = 'yes'; c.querySelector('.today').classList.remove('today'); }");
        await page.GetByRole(AriaRole.Button).Filter(new() { HasText = "Camping by the lake" }).First.ClickAsync();
        await page.EvaluateAsync("document.dispatchEvent(new Event('visibilitychange'))");
        await page.WaitForTimeoutAsync(1000);
        await Expect(page.Locator("#cal[data-old]")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape");
        await page.EvaluateAsync("document.dispatchEvent(new Event('visibilitychange'))");
        await Expect(page.Locator("#cal[data-old]")).ToHaveCountAsync(0);
        await Expect(page.Locator($"td.today[data-day='{Key(Today)}']")).ToHaveCountAsync(1);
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
        // A press that's let go of elsewhere fetches the page, and chooses nothing.
        async Task<string?> KeptAsync() => (await page.Context.CookiesAsync()).FirstOrDefault(c => c.Name == "foyer.calendar")?.Value;
        var fetched = page.WaitForResponseAsync(r => r.Url.Contains("view=week", StringComparison.Ordinal));
        await page.GetByRole(AriaRole.Link, new() { Name = "Week", Exact = true }).HoverAsync();
        await page.Mouse.DownAsync();
        await (await fetched).FinishedAsync();
        await page.Mouse.MoveAsync(640, 700);
        await page.Mouse.UpAsync();
        Assert.Null(await KeptAsync());
        await page.GetByRole(AriaRole.Link, new() { Name = "Week", Exact = true }).ClickAsync();
        await Expect(page.Locator(".week")).ToBeVisibleAsync();
        Assert.Equal("week", await KeptAsync());
        await Expect(page.Locator(".now")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Next", Exact = true }).ClickAsync();
        await Expect(page.Locator(".now")).ToHaveCountAsync(0);
        await page.GoBackAsync();
        await Expect(page.Locator(".now")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Today", Exact = true }).First.ClickAsync();
        await Expect(page.Locator(".hero, .head").First).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Calendar", Exact = true }).ClickAsync();
        await Expect(page.Locator(".week")).ToBeVisibleAsync();
    }

    /// <summary>A page fetched ahead while a part was slow isn't the one shown, once the part answers.</summary>
    [Fact]
    public async Task A_page_fetched_ahead_without_a_part_is_fetched_again()
    {
        var part = new Dawdler { DatesWait = Timeout.InfiniteTimeSpan };
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "epsilon"], () => [new Alpha(), part], null, "--Home:PartAnswer=1000");
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 1280, Height = 900 } });
        var ahead = await page.WaitForResponseAsync(r => new Uri(r.Url).AbsolutePath == "/calendar");
        Assert.Contains("class=\"gone\"", await ahead.TextAsync(), StringComparison.Ordinal);
        await page.WaitForTimeoutAsync(200);
        part.DatesWait = TimeSpan.Zero;
        await page.GetByRole(AriaRole.Link, new() { Name = "Calendar", Exact = true }).ClickAsync();
        await Expect(page.Locator(".month")).ToBeVisibleAsync();
        await Expect(page.Locator("main .gone")).ToHaveCountAsync(0);
    }

    /// <summary>The Home that's there without a connection is the last whole one, not a later one that a part was too slow for.</summary>
    [Fact]
    public async Task The_home_thats_kept_stays_whole_when_a_part_is_slow()
    {
        const string Saved = "async () => (await (await caches.open('foyer-pages-v1')).match('/'))?.headers.get('X-Saved') ?? ''";
        const string Lacks = "async () => (await (await (await caches.open('foyer-pages-v1')).match('/')).text()).includes('Some of what Epsilon has')";
        var part = new Dawdler();
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "epsilon"], () => [new Alpha(), part], null, "--Home:PartAnswer=1000");
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 390, Height = 844 } });
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
        await page.UntilAsync($"async () => (await ({Saved})()) !== ''");
        // Whatever was still being saved is by now.
        await page.WaitForTimeoutAsync(3000);
        var whole = await page.EvaluateAsync<string>(Saved);

        part.LookWait = Timeout.InfiniteTimeSpan;
        await page.ReloadAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Some of what Epsilon has isn't here just now");
        await page.WaitForTimeoutAsync(5000);
        Assert.Equal((whole, false), (await page.EvaluateAsync<string>(Saved), await page.EvaluateAsync<bool>(Lacks)));

        // An app that's closed to them meanwhile goes from it, though the rest is still slow. What they may open comes first.
        using var api = await foyer.ApiAsync("parent");
        var people = System.Text.Json.JsonDocument.Parse(await api.GetStringAsync("/v1/people", TestContext.Current.CancellationToken)).RootElement.GetProperty("people").EnumerateArray();
        var robin = people.First(p => p.GetProperty("name").GetString() == "robin").GetProperty("id").GetString();
        const string Dinner = "async () => (await (await (await caches.open('foyer-pages-v1')).match('/')).text()).includes('/alpha/')";
        Assert.True(await page.EvaluateAsync<bool>(Dinner));
        (await api.PatchAsync($"/v1/people/{robin}/access", new StringContent("""{"changes":{"alpha":false}}""", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        await page.ReloadAsync();
        await page.UntilAsync($"async () => !(await ({Dinner})())");
        await page.Context.SetOfflineAsync(true);
        await page.ReloadAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Some of what Epsilon has isn't here just now");
        await Expect(page.Locator("main a[href^='/alpha/']")).ToHaveCountAsync(0);

        // Back online, the saved page loads itself again.
        part.LookWait = TimeSpan.Zero;
        await page.Context.SetOfflineAsync(false);
        await page.UntilAsync($"async () => !(await ({Lacks})())");
    }

    /// <summary>The household's day, from Settings to the heading, without a restart.</summary>
    [Fact]
    public async Task Weeks_start_on_the_day_chosen_in_settings()
    {
        await using var foyer = await StartAsync();
        var page = await SignInAsync(foyer, new() { ViewportSize = new() { Width = 390, Height = 844 } });
        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByRole(AriaRole.Link, new() { Name = "Change it in Settings" }).ClickAsync();
        await Expect(page.Locator("[id='home.week_starts']")).ToBeInViewportAsync();
        await page.GetByLabel("Weeks start on", new() { Exact = true }).SelectOptionAsync("Saturday");
        await page.Locator("[id='home.week_starts-save']").ClickAsync();
        await Expect(page.Locator("[id='home.week_starts']")).ToContainTextAsync("Changed by robin on", new() { IgnoreCase = true });
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("thead th").First).ToContainTextAsync("Saturday");
        // And one's own, where the calendar's other choices are.
        await page.GotoAsync(foyer.Address + "calendar/calendars");
        await page.GetByLabel("Weeks start on, for you").SelectOptionAsync("Sunday");
        await page.Locator("#weeks-save").ClickAsync();
        await Expect(page.Locator("#weeks-said")).ToHaveTextAsync("Saved.");
        await page.GotoAsync(foyer.Address + "calendar");
        await Expect(page.Locator("thead th").First).ToContainTextAsync("Sunday");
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
        var sizes = new List<string>();
        foreach (var width in new[] { 390, 1280 })
        {
            foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
            {
                var page = await SignInAsync(foyer, new() { HasTouch = width == 390, ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
                foreach (var view in new[] { "month", "week", "list" })
                {
                    var answer = await page.GotoAsync($"{foyer.Address}calendar?view={view}");
                    var body = await answer!.BodyAsync();
                    using var small = new MemoryStream();
                    await using (var zip = new System.IO.Compression.GZipStream(small, System.IO.Compression.CompressionLevel.Fastest, true)) await zip.WriteAsync(body, Ct);
                    if (width == 390 && scheme == ColorScheme.Light) sizes.Add($"{view}: {body.Length / 1024.0:0.0} KiB, {small.Length / 1024.0:0.0} KiB compressed");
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

        await File.WriteAllLinesAsync(Path.Combine(folder, "calendar-sizes.txt"), sizes, Ct);
    }
}
