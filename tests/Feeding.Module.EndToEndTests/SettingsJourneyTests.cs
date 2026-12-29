using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Foyer.EndToEndTests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>What a home chose for Feeding, where only a browser shows it: the scripts go by the page's figures. What each is while nobody has chosen, the other journeys show.</summary>
public class SettingsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Fact]
    public async Task The_scripts_go_by_what_was_chosen()
    {
        await using var app = await FeedingApp.StartAsync(Containers, null,
            "--Feeding:TimeStep=1", "--Feeding:TimeLeap=20", "--Feeding:StillFeeding=300",
            "--Feeding:BreakfastEnds=09:30", "--Feeding:LunchEnds=13:00", "--Feeding:SnackEnds=16:00", "--Feeding:PageRefresh=00:00:05");
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(4) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;

        // Begun four hours ago, and never ended: the script leaves it where the page put it.
        await Expect(page.Locator("#today [data-going]")).ToBeVisibleAsync();

        await page.GotoAsync(app.Address + "feeding/log/feed");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "1 minute earlier", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "20 minutes later", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "5 minutes earlier", Exact = true })).ToHaveCountAsync(0);
        // Two days ago, as a time to come isn't moved to.
        await page.Locator("[name=date]").FillAsync(DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await page.Locator("[name=time]").FillAsync("10:00");
        await page.GetByRole(AriaRole.Button, new() { Name = "20 minutes later", Exact = true }).ClickAsync();
        await Expect(page.Locator("[name=time]")).ToHaveValueAsync("10:20");
        await visit.LooksRightAsync("settings-time-buttons");

        // The meal by the time, to the minute.
        await page.GotoAsync(app.Address + "feeding/log/solids");
        foreach (var (time, meal) in ((string, string)[])[("09:29", "1"), ("09:30", "2"), ("13:00", "4"), ("16:00", "3")])
        {
            await page.Locator("[name=time]").FillAsync(time);
            await Expect(page.Locator($"[name=meal_of_day][value='{meal}']")).ToBeCheckedAsync();
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_change_that_wasnt_made_is_said_in_its_row_and_thats_where_they_are(bool script)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        await app.TurnAsync(Switches.Solids, false, second);
        await using var visit = await Visit.StartAsync(Browsers, app, script, 390, false);
        var page = visit.Page;
        await page.GotoAsync($"{app.Address}feeding/baby?baby={second}");
        // Chosen by somebody else since the page was shown, so what this would put back isn't there.
        await app.TurnAsync(Switches.Solids, true, second);
        await page.Locator("#on-solids-back").ClickAsync();
        var why = page.Locator("#on-solids-wrong");
        await Expect(why).ToHaveTextAsync("That wasn't changed. Try again.");
        await Expect(why).ToBeInViewportAsync();
        await Expect(page.Locator("#on-solids")).ToHaveAttributeAsync("aria-describedby", "on-solids-about on-solids-wrong");
        if (script) await Expect(why).ToBeFocusedAsync();
        await visit.LooksRightAsync($"settings-refused{(script ? "" : "-no-script")}");
    }

    [Theory, InlineData(390, false), InlineData(390, true), InlineData(1440, false)]
    public async Task Feedings_page_in_settings_fits(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "settings/apps/feeding");
        // As it opens, then with all that's folded.
        if (Environment.GetEnvironmentVariable("FEEDING_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, $"settings-feeding-{width}{(dark ? "-dark" : "")}-top.png") });
        await page.EvaluateAsync("() => document.querySelectorAll('#main details').forEach(d => { d.open = true; })");
        // Never where it has to be opened to be read.
        await Expect(page.GetByText("It isn't advice on how much to give.")).ToHaveCountAsync(2);
        Assert.Equal(0, await page.Locator("#main details details, #main .each details, #main .setting details").Filter(new() { HasText = "It isn't advice" }).CountAsync());
        Assert.True(await page.EvaluateAsync<bool>("() => { const m = document.getElementById('main'); return m.scrollWidth <= m.clientWidth; }"));
        if (Environment.GetEnvironmentVariable("FEEDING_SHOTS") is not { Length: > 0 } folder) return;
        // All of it: the page scrolls inside #main.
        var height = await page.EvaluateAsync<int>("() => { const m = document.getElementById('main'); return Math.ceil(innerHeight - m.clientHeight + m.scrollHeight); }");
        await page.SetViewportSizeAsync(width, height);
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"settings-feeding-{width}{(dark ? "-dark" : "")}.png") });
    }
}
