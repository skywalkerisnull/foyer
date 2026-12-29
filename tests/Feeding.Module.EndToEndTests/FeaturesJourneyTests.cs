using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>Something turned off on a child's own page, and how the pages look with little left.</summary>
public class FeaturesJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory, InlineData(390, false), InlineData(390, true), InlineData(1440, false), InlineData(1440, true)]
    public async Task What_a_child_doesnt_need_is_turned_off_on_their_page_and_the_rest_still_fits(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren", UpdateTime = (await api.GetAsync<Baby>("baby")).UpdateTime });
        var second = (await api.PostAsync<Baby>("babies", new Baby { Name = "Jay", ClientId = Rest.NewId() })).Id;
        foreach (var baby in (int[])[1, second])
        {
            await api.PostAsync<Feed>($"feeds?baby_id={baby}", new Feed { Breast = true, BreastMinutes = 12, VitaminD = true, Time = Rest.Ago(2) });
            await api.PostAsync<Nappy>($"nappies?baby_id={baby}", new Nappy { Wet = NappySize.Small, Time = Rest.Ago(1) });
        }

        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var (page, look) = (visit.Page, $"features-{width}{(dark ? "-dark" : "")}");
        await page.GotoAsync($"{app.Address}feeding/today?baby={second}");
        await visit.LooksRightAsync(look + "-1-today-all");

        await page.GotoAsync($"{app.Address}feeding/baby?baby={second}");
        await page.Locator("#features").EvaluateAsync("e => e.scrollIntoView()");
        await visit.LooksRightAsync(look + "-2-child");
        await page.Locator("#on-solids").ClickAsync();
        await Expect(page.Locator("#on-solids")).Not.ToBeCheckedAsync();
        await Expect(page.GetByText("Off. Foods, meals")).ToBeVisibleAsync();
        await visit.LooksRightAsync(look + "-3-child-solids-off");
        await app.TurnAsync(Switches.Solids, false, second);
        await page.GotoAsync($"{app.Address}feeding/today?baby={second}");
        await Expect(page.Locator("#today").GetByText("Solids")).ToHaveCountAsync(0);
        await visit.LooksRightAsync(look + "-4-today-no-solids");

        // A sheet that was open when its kind was turned off keeps what was typed.
        await page.Locator("#today .kinds a", new() { HasText = "Event" }).ClickAsync();
        await page.Locator("#log input[name=title]").FillAsync("Zoo visit");
        await app.TurnAsync(Switches.Events, false, second);
        await page.Locator("#log .btns .btn.p").ClickAsync();
        await Expect(page.Locator("#log").GetByText("Events is turned off for Jay")).ToBeVisibleAsync();
        await visit.LooksRightAsync(look + "-5-sheet-off");
        await app.TurnAsync(Switches.Events, true, second);
        await page.Locator("#log").GetByText("Try again", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#log form")).ToHaveCountAsync(0);
        Assert.Equal("Zoo visit", Assert.Single((await api.GetAsync<ListEventsResponse>($"events?all_time=true&baby_id={second}")).Events).Title);

        // Two kinds left, then one, then none.
        foreach (var off in (string[])[Switches.Events, Switches.Medicines, Switches.VitaminD, Switches.Measurements, Switches.Sleep]) await app.TurnAsync(off, false, second);
        await page.GotoAsync($"{app.Address}feeding/today?baby={second}");
        await Expect(page.Locator("#today .kinds a")).ToHaveCountAsync(2);
        await visit.LooksRightAsync(look + "-6-today-two");
        await page.GotoAsync($"{app.Address}feeding/more?baby={second}");
        await Expect(page.Locator(".round .six a")).ToHaveCountAsync(2);
        await visit.LooksRightAsync(look + "-7-more-two");
        await app.TurnAsync(Switches.Nappies, false, second);
        await page.GotoAsync($"{app.Address}feeding/today?baby={second}");
        await visit.LooksRightAsync(look + "-8-today-one");
        await app.TurnAsync(Switches.Feeds, false, second);
        await page.GotoAsync($"{app.Address}feeding/today?baby={second}");
        await Expect(page.GetByText("Everything that can be logged is turned off for Jay")).ToBeVisibleAsync();
        await visit.LooksRightAsync(look + "-9-today-none");
        await page.GotoAsync($"{app.Address}feeding/today?baby=1");
        await Expect(page.Locator("#today .kinds a")).ToHaveCountAsync(8);
    }
}
