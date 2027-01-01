using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>Only wet or poo, and then none: on a phone and a desktop, light and dark, with scripts and as a plain form. Pictures where FEEDING_SHOTS says.</summary>
public class NappyLoggingJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory]
    [InlineData(true, 390, false), InlineData(false, 390, true), InlineData(true, 1440, true), InlineData(false, 1440, false)]
    public async Task Basic_then_not_any_more(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var full = await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(3), Dirty = NappySize.Medium, Colour = NappyColour.Blood });
        await app.SetAsync("feeding.nappy_logging", "basic");
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        var look = $"{width}-{(dark ? "dark" : "light")}";

        await OpenAsync(page, "Nappy");
        // The whole button is the tick's.
        await page.Locator("[name=had_wet]").CheckAsync();
        await page.Locator("[name=had_dirty]").CheckAsync();
        await visit.LooksRightAsync("basic-" + look);
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("Wet, Dirty");
        await visit.LooksRightAsync("today-basic-" + look);

        await page.GotoAsync(app.Address + $"feeding/timeline/nappy/{full.Id}");
        await Expect(page.Locator("main")).ToContainTextAsync("colour blood");
        await visit.LooksRightAsync("edit-full-while-basic-" + look);

        await app.SetAsync("feeding.nappy_logging", "none");
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("#today")).Not.ToContainTextAsync("Last nappy");
        await Expect(page.Locator("main a[href*='/feeding/log/nappy']")).ToHaveCountAsync(0);
        await visit.LooksRightAsync("today-none-" + look);
    }

    [Theory, InlineData(390, false), InlineData(1440, true)]
    public async Task The_full_form_and_a_basic_one_in_it(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var basic = await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(1), Wet = NappySize.NotSaid });
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + $"feeding/timeline/nappy/{basic.Id}");
        await Expect(page.Locator("input[name=wet]:checked")).ToHaveCountAsync(0);
        await visit.LooksRightAsync($"edit-basic-while-full-{width}-{(dark ? "dark" : "light")}");
    }

    [Fact]
    public async Task Logged_with_no_connection()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await app.SetAsync("feeding.nappy_logging", "basic");
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        // Today too, which is where saving goes. Asked again and again: WaitForFunction takes a promise for a yes.
        for (var tries = 0; !await page.EvaluateAsync<bool>("() => caches.open('foyer-pages-v1').then(c => c.keys()).then(k => ['today', 'log/nappy'].every(p => k.some(r => r.url.endsWith('/feeding/' + p))))"); tries++)
        {
            Assert.True(tries < 225, "The pages were never kept.");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        visit.Away = true;
        await app.GoAsync();
        await page.GotoAsync(app.Address + "feeding/log/nappy");
        await page.EvaluateAsync("() => foyer.wentOffline()");
        // Neither ticked would certainly be refused, so it isn't kept.
        await Button(page, "Save").ClickAsync();
        Assert.NotEqual("", await page.Locator("[name=had_wet]").EvaluateAsync<string>("box => box.validationMessage"));
        await page.Locator("[name=had_wet]").CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today .waits li")).ToHaveCountAsync(1);
        await app.ReturnAsync();
        await page.EvaluateAsync("() => dispatchEvent(new Event('online'))");
        await Expect(page.Locator("#today .waits")).ToHaveCountAsync(0, new() { Timeout = 25_000 });
        using var api = await app.ApiAsync();
        Assert.Equal(NappySize.NotSaid, Assert.Single((await api.GetAsync<ListNappiesResponse>("nappies")).Nappies).Wet);
    }
}
