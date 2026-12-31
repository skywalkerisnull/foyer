using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class LookBackJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Looking_back_over_a_week(bool script, int width, bool dark)
    {
        await using var model = await ModelGateway.StartAsync();
        // Home is where it's evening, so that now starts off a phone's screen.
        await using var app = await FeedingApp.StartAsync(Containers, null, [.. model.Settings, "--Home:TimeZone=" + TimeZoneInfo.GetSystemTimeZones().First(z => z.HasIanaId && z.Id.Contains('/') && TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, z).Hour is 21 or 22).Id]);
        using var api = await app.ApiAsync();
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        for (var day = 0; day < 5; day++)
        {
            var ago = 24 * day;
            await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.Ago(ago + 14), EndTime = Rest.Ago(ago + 6) });
            for (var n = 0; n < 5; n++) await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90 + n, Time = Rest.Ago(ago + 0.5 + n * 3) });
            for (var n = 0; n < 4; n++) await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Medium, Time = Rest.Ago(ago + 1 + n * 3.5) });
            await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.Ago(ago + 2) });
        }

        var wrong = await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(4) });
        await api.SendAsync<DeleteFeedResponse>(HttpMethod.Delete, $"feeds/{wrong.Id}");

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        // The tabs are the way there.
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Timeline" }).ClickAsync();
        await Expect(page.Locator(".strip.ribbon").First).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("ribbon", script, width));
        await WholeDayAsync();
        // Four days at a look on a phone.
        if (width == 390) Assert.InRange((await page.Locator("section[data-day] .strip").Nth(3).BoundingBoxAsync())!.Y, 0, 700);

        await page.GetByRole(AriaRole.Navigation, new() { Name = "View" }).GetByRole(AriaRole.Link, new() { Name = "Lanes" }).ClickAsync();
        await Expect(page.Locator(".strip.lanes").First).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("lanes", script, width));
        await WholeDayAsync();
        // What can't be pressed there is in the day's list.
        await page.GetByRole(AriaRole.Link, new() { Name = "Yesterday as a list" }).ClickAsync();
        await Expect(page.Locator("section[data-day]").First.Locator("h2")).ToHaveTextAsync("Yesterday");
        await Expect(page.Locator("section[data-day]").First.Locator(".li[data-entry^=dose]")).ToHaveCountAsync(1);
        await page.GoBackAsync();

        async Task WholeDayAsync()
        {
            var (strip, edge) = (await page.Locator("section[data-day] .strip").First.BoundingBoxAsync(), await page.EvaluateAsync<double>("() => document.documentElement.clientWidth"));
            Assert.InRange(strip!.X + strip.Width, 0, edge);
            await Expect(page.Locator(".now").First).ToBeInViewportAsync();
            Assert.Empty(await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('#live-days *')].filter(e => ['auto', 'scroll'].includes(getComputedStyle(e).overflowX)).map(e => e.className)"));
        }

        // Two kinds of the nine, over a month.
        await page.GetByText("Filter", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#tl-kinds input:checked")).ToHaveCountAsync(9);
        await page.GetByRole(AriaRole.Link, new() { Name = "None", Exact = true }).ClickAsync();
        await Expect(page.Locator("#live-days")).ToContainTextAsync("No kinds are ticked");
        await Expect(page.Locator("#tl-kinds input:checked")).ToHaveCountAsync(0);
        await page.GetByLabel("Feeds", new() { Exact = true }).CheckAsync();
        // Each follows at once, and the tick just made keeps the focus. Without scripts there's a button.
        if (script)
        {
            await Expect(page.Locator("#sift-says")).ToHaveTextAsync("Filter: 1 of 9");
            await Expect(page.GetByLabel("Feeds", new() { Exact = true })).ToBeFocusedAsync();
        }

        await page.GetByLabel("Medicines", new() { Exact = true }).CheckAsync();
        await visit.LooksRightAsync(Named("filter", script, width));
        // What's for a page without scripts isn't shown as text on one with them.
        if (script) Assert.DoesNotContain("<button", await page.Locator("main").InnerTextAsync());
        if (!script) await Button(page, "Show").First.ClickAsync();
        await Expect(page.Locator("#sift-says")).ToHaveTextAsync("Filter: 2 of 9");
        await Expect(page.Locator(".mk-nappy, [data-entry^=nappy]")).ToHaveCountAsync(0);
        // Still the last seven days, tomorrow too.
        await Expect(page.Locator("nav.seg[aria-label='How many days'] [aria-current=page]")).ToHaveTextAsync("7d");
        await page.GetByRole(AriaRole.Link, new() { Name = "30 days" }).ClickAsync();
        await Expect(page.Locator("#live-days")).ToHaveAttributeAsync("data-days", "30");
        await page.GetByRole(AriaRole.Link, new() { Name = "All", Exact = true }).ClickAsync();
        await Expect(page.Locator("[data-entry^=nappy]").First).ToBeAttachedAsync();
        await Expect(page.Locator("#tl-kinds input:checked")).ToHaveCountAsync(9);
        await Expect(page.Locator("#tl-kinds")).ToBeVisibleAsync();

        // Days of their own, and one that's been deleted.
        await page.GetByRole(AriaRole.Link, new() { Name = "Dates" }).ClickAsync();
        var from = page.GetByLabel("From", new() { Exact = true });
        await from.FillAsync(DateTime.Parse(await page.GetByLabel("To", new() { Exact = true }).InputValueAsync(), System.Globalization.CultureInfo.InvariantCulture).AddDays(-2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (script)
        {
            await from.BlurAsync();
            await Expect(page.Locator("#live-days")).ToHaveAttributeAsync("data-days", "3");
            await visit.LooksRightAsync(Named("dates", script, width));
            // Half typed, it isn't a date to go to.
            await from.EvaluateAsync("e => { e.value = '0002-07-01'; e.dispatchEvent(new Event('change', { bubbles: true })); }");
            await Task.Delay(600, TestContext.Current.CancellationToken);
        }
        else await Button(page, "Show").First.ClickAsync();
        await Expect(page.Locator("#live-days")).ToHaveAttributeAsync("data-days", "3");
        if (!script) await visit.LooksRightAsync(Named("dates", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Show what's been deleted" }).ClickAsync();
        await Expect(page.Locator($"[data-entry=feed-{wrong.Id}]").First).ToBeAttachedAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Hide what's been deleted" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Show what's been deleted" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "7 days" }).ClickAsync();
        await Expect(page.Locator("#live-days")).ToHaveAttributeAsync("data-days", "7");

        await page.GetByRole(AriaRole.Link, new() { Name = "Earlier" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Later" })).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(page.Locator("nav.seg[aria-label=View] [aria-current=page]")).ToHaveTextAsync("Lanes");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Later" })).ToBeVisibleAsync();

        // All the days shown, to Lumen: written there, to be sent or not.
        await page.GotoAsync(app.Address + "feeding/timeline?days=30");
        await page.GetByRole(AriaRole.Link, new() { Name = "Summarise the last 30 days" }).ClickAsync();
        await Expect(page.Locator("main textarea[name=text]")).ToHaveValueAsync("Summarise the last 30 days.");
        await Expect(page.GetByRole(AriaRole.Radio, new() { Name = "30 days" })).ToBeCheckedAsync();
    }
}

public class RibbonJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    /// <summary>What's said of a day is what's drawn for it, and each mark is where its kind is: what went in above the track, the rest below, each with a shape of its own.</summary>
    [Theory, MemberData(nameof(Ways))]
    public async Task A_day_says_what_it_draws(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Home:TimeZone=Australia/Brisbane");
        using var api = await app.ApiAsync();
        // On 2 July there: until 06:00 from the night before, 12:00 to 13:30, and from 21:00 into the next.
        foreach (var (from, to) in ((string, string)[])[("2026-07-01T09:00Z", "2026-07-01T20:00Z"), ("2026-07-02T02:00Z", "2026-07-02T03:30Z"), ("2026-07-02T11:00Z", "2026-07-02T19:00Z")]) await api.PostAsync<Sleep>("sleeps", new Sleep { StartTime = Rest.At(from), EndTime = Rest.At(to) });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.At("2026-07-01T21:00Z") });
        var pear = await api.FoodAsync("Pear");
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { FoodIds = { pear.Id }, MealOfDay = MealOfDay.Lunch, TimeZone = "Australia/Brisbane", Time = Rest.At("2026-07-02T04:00Z") });
        await api.PostAsync<Nappy>("nappies", new Nappy { Wet = NappySize.Small, Time = Rest.At("2026-07-01T23:00Z") });
        var medicine = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = medicine.Id, Time = Rest.At("2026-07-02T06:00Z") });

        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/timeline?from=2026-07-02&day=2026-07-02&view=ribbon");
        var day = page.Locator("section[data-day='2026-07-02']");
        await Expect(day).ToContainTextAsync("1 feed, 1 nappy, 10h 30m sleep");
        Assert.InRange(await day.EvaluateAsync<double>("e => { const track = e.querySelector('.track').getBoundingClientRect().width; return [...e.querySelectorAll('.k-sleep')].reduce((all, one) => all + one.getBoundingClientRect().width, 0) / track * 24; }"), 10.4, 10.6);
        var looks = await day.EvaluateAsync<string[]>("""
            e => { const track = e.querySelector('.track').getBoundingClientRect(), middle = track.top + track.height / 2;
              return ['feed', 'solids', 'nappy', 'dose'].map(kind => { const mark = e.querySelector('.k-' + kind), at = mark.getBoundingClientRect(), head = getComputedStyle(mark, '::before');
                return `${kind} ${at.top + at.height / 2 < middle ? 'above' : 'below'} ${head.display === 'none' ? 'plain' : head.borderRadius === '50%' ? 'round' : 'flat'} ${at.width}x${at.height}`; }); }
            """);
        Assert.Equal(["feed above plain 24x24", "solids above round 24x24", "nappy below plain 24x24", "dose below flat 24x24"], looks);
        await visit.LooksRightAsync(Named("ribbon-day", script, width));

        // By its name, with the keyboard, as before.
        var mark = day.GetByRole(AriaRole.Link, new() { Name = "Formula, 90 mL F, 07:00" });
        await Expect(mark).ToHaveAttributeAsync("title", "Formula, 90 mL F, 07:00");
        await mark.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync("90");
        Assert.Contains($"/feeding/timeline/feed/{feed.Id}", script ? await mark.GetAttributeAsync("href") : page.Url, StringComparison.Ordinal);
    }
}

public class EventsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Finding_a_first(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Event>("events", new Event { Title = "First laugh", Category = EventCategory.Milestone, Time = Rest.Ago(24 * 200) });
        await api.PostAsync<Event>("events", new Event { Title = "Six week check", Category = EventCategory.Medical, Notes = "All well", Time = Rest.Ago(24 * 90) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Events" }).ClickAsync();
        await Expect(page.Locator("#live-events")).ToContainTextAsync("Six week check");
        await visit.LooksRightAsync(Named("events", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Milestone" }).ClickAsync();
        await Expect(page.Locator("#live-events")).Not.ToContainTextAsync("Six week check");
        await page.GetByRole(AriaRole.Link, new() { Name = "First laugh" }).ClickAsync();
        await Expect(page.GetByLabel("What happened")).ToHaveValueAsync("First laugh");
    }
}

public class CorrectJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, MemberData(nameof(Ways))]
    public async Task Changing_deleting_and_undoing(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(0.1) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/timeline?view=list");
        var row = page.Locator($"[data-entry=feed-{feed.Id}]").First;
        await visit.LooksRightAsync(Named("list", script, width));
        await row.GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.GetByLabel("Formula, mL", new() { Exact = true })).ToHaveValueAsync("90");

        // The other parent gets in first.
        feed.FormulaMl = 140;
        await api.PutAsync<Feed>($"feeds/{feed.Id}", feed);
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("95");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator(".clash")).ToContainTextAsync("Formula 140 mL");
        await Expect(page.Locator(".clash")).ToContainTextAsync("Formula 95 mL");
        await visit.LooksRightAsync(Named("clash", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(row).ToContainTextAsync("95 mL");

        await row.GetByRole(AriaRole.Link).ClickAsync();
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Feed deleted");
        await Expect(row).ToHaveCountAsync(0);
        await visit.LooksRightAsync(Named("deleted", script, width));
        await Button(page, "Undo").ClickAsync();
        await Expect(row).ToContainTextAsync("95 mL");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "List", Exact = true })).ToHaveAttributeAsync("aria-current", "page");
    }
}
