using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>The bills of a year, and saying when to be reminded of one.</summary>
public sealed class BillsYearJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_bill_is_found_in_the_year_and_given_a_reminder_of_its_own(bool phone)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SpendAsync(new(2026, 1, 12), -124_000, "Car insurer", "Insurance");
        await scene.Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Car insurance", Kind = RecurringKind.Bill, AccountId = scene.Everyday.Id, CategoryId = scene.Category("Insurance"), AmountCents = -130_000,
            Frequency = Frequency.Yearly, FirstDue = Scene.Day(new(2027, 1, 14)), MatchText = "Car insurer",
        });
        // Nobody has added this one.
        foreach (var month in new[] { 3, 6, 9, 12 }) await scene.SpendAsync(new(2026, month, 3), -30_000, "Water Co", "");
        var page = await scene.SignInAsync(phone: phone);

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/recurring");
        await page.Locator("main .switch").GetByRole(AriaRole.Link, new() { Name = "Year", Exact = true }).ClickAsync();
        await Expect(page).ToHaveURLAsync(scene.Host.BaseUrl + "/prospera/recurring?show=year");
        await Expect(page.Locator("main figure.chart")).ToBeVisibleAsync();
        var insurance = page.Locator("main .due-rows li", new() { HasText = "Car insurance" });
        await Expect(insurance).ToContainTextAsync("$1,240.00 last time, on 12 Jan 2026");
        await Expect(page.Locator("main .due-rows li", new() { HasText = "Water Co" }).First).ToContainTextAsync("Likely");
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));

        await page.OpenPanelAsync("Car insurance");
        await Expect(page.Locator("#over")).ToContainTextAsync("$1,240.00 last time, on 12 January 2026");
        await Expect(page.Locator("#over dl")).ToContainTextAsync("By its size");
        await page.Locator("#over").GetByRole(AriaRole.Link, new() { Name = "Change", Exact = true }).ClickAsync();
        var form = page.Locator("#over form[action*='/edit']");
        await form.Locator("summary", new() { HasText = "More options" }).ClickAsync();
        await form.GetByLabel("Remind us").SelectOptionAsync(new SelectOptionValue { Label = "A week before" });
        Assert.Empty(await page.EvaluateAsync<string[]>(Checks.TooWide));
        await form.Locator("button[type=submit], button:not([type])").First.ClickAsync();
        await Expect(page.Locator("#over")).ToBeHiddenAsync();

        await page.OpenPanelAsync("Car insurance");
        await Expect(page.Locator("#over dl")).ToContainTextAsync("A week before");
    }
}
