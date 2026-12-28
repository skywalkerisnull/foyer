using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class RoundJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    /// <summary>One tap from any page to any of the six, and the last feed there keeps up.</summary>
    [Theory, InlineData(true, 360, false), InlineData(true, 390, true), InlineData(true, 1100, false), InlineData(true, 1440, true), InlineData(false, 390, false)]
    public async Task Logging_is_one_tap_from_any_page(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(3) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/charts/sleep");
        var above = page.Locator(".above");
        foreach (var name in new[] { "Feed", "Nappy", "Sleep", "Solids", "Medicine", "Measure" })
        {
            var box = (await above.GetByRole(AriaRole.Link, new() { Name = name, Exact = true }).BoundingBoxAsync())!;
            Assert.True(box is { Width: >= 44, Height: >= 44 } && box.X >= 0 && box.X + box.Width <= width, $"{name} is {box.Width} by {box.Height} at {box.X}, of {width}.");
        }

        // As in today's app, a phone has only the buttons.
        var last = above.GetByText("Last feed");
        await (width < 800 ? Expect(last).ToBeHiddenAsync() : Expect(last).ToBeVisibleAsync());
        await visit.LooksRightAsync($"round-{width}{(script ? "" : "-plain")}");
        if (width >= 1440) await Expect(page.Locator(".beside").GetByRole(AriaRole.Link, new() { Name = "Growth" })).ToBeVisibleAsync();

        await above.GetByRole(AriaRole.Link, new() { Name = "Feed", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync(new() { Force = true });
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("120");
        await page.Locator("main").GetByRole(AriaRole.Button, new() { NameRegex = new("^Save") }).ClickAsync();
        if (!script)
        {
            await Expect(page.Locator("#today")).ToContainTextAsync("120 mL");
            return;
        }

        await Expect(page.Locator("dialog.fd-sheet")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(app.Address + "feeding/charts/sleep");
        if (width >= 800) await Expect(above).ToContainTextAsync("0m");
    }
}
