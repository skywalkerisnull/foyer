using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>Choosing the day budget weeks start on, as someone does it: from the budget's settings, on a phone and without scripts.</summary>
public sealed class WeekStartJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_day_is_chosen_looked_at_changed_and_put_back(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SetUpAsync();
        var page = await scene.SignInAsync(javaScript, phone: true);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/week/settings");

        await page.GetByRole(AriaRole.Link, new() { Name = "Change the day" }).ClickAsync();
        await ChangeToAsync("Sunday", "Sun 20 Dec to Sat 26 Dec");
        await page.GotoAsync(scene.Host.BaseUrl + $"/prospera/week?budget={scene.Alex.Id}");
        await Expect(page.Locator("main")).ToContainTextAsync("20 to 26 Dec");

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/week/starts");
        await ChangeToAsync("Monday", "Mon 21 Dec to Sun 27 Dec");
        await page.GotoAsync(scene.Host.BaseUrl + $"/prospera/week?budget={scene.Alex.Id}");
        await Expect(page.Locator("main")).ToContainTextAsync("21 to 27 Dec");

        async Task ChangeToAsync(string day, string week)
        {
            await page.GetByLabel("First day of the week").SelectOptionAsync(day);
            await page.GetByRole(AriaRole.Button, new() { Name = "See what changes" }).ClickAsync();
            await Expect(page.GetByText(week).First).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = $"Start weeks on {day}" }).ClickAsync();
            await Expect(page.GetByText($"Your budget weeks start on {day} now.")).ToBeVisibleAsync();
        }
    }
}
