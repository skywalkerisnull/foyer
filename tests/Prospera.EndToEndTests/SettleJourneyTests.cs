using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>One payment from the joint account for several purchases on Sam's card.</summary>
public sealed class SettleJourneyTests(E2eFixture fixture)
{
    [Fact]
    public async Task A_payment_settles_the_only_purchases_that_fit_and_a_person_chooses_where_two_ways_do()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var (card, _) = await scene.SamsCardAsync();
        await scene.ShareAsync();
        await scene.PayCardAsync(card, new(2026, 12, 11), 21_247);
        await scene.PayCardAsync(card, new(2026, 12, 12), 6_050);
        var page = await scene.SignInAsync(phone: true);

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/attention");
        await page.GetByRole(AriaRole.Link, new() { NameRegex = new("^Settle:") }).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=settled]")).ToContainTextAsync("Settled by Prospera: the only 3 purchases in 14 days that come to it.");
        await page.Locator("[aria-labelledby=waiting]").GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=sets]")).ToContainTextAsync("2 sets of purchases come to exactly this");

        // Ticking adds up as it goes.
        await page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Lunch bar") }).CheckAsync();
        await Assertions.Expect(page.Locator("[data-pick-left]")).ToHaveTextAsync("$18.50 of $60.50, $42.00 to go");
        await page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Bookshop") }).CheckAsync();
        await Assertions.Expect(page.Locator("[data-pick-left]")).ToHaveTextAsync("$60.50 of $60.50, all of it");
        await page.ClickAsync("button:text-is('It was the ticked ones')");
        await Assertions.Expect(page.Locator("[aria-labelledby=settled]")).ToContainTextAsync("Chosen by hand.");
        await Assertions.Expect(page.Locator("[aria-labelledby=waiting]")).ToHaveCountAsync(0);

        await page.Locator("[aria-labelledby=settled]").GetByRole(AriaRole.Button, new() { NameRegex = new("212[.]47") }).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=waiting]")).ToContainTextAsync("Prospera asks because someone took this back before.");

        // One tap confirms the one that fits, from the list.
        await page.Locator("[aria-labelledby=waiting]").GetByRole(AriaRole.Button, new() { NameRegex = new("^It was these") }).ClickAsync();
        await Assertions.Expect(page.Locator("[aria-labelledby=waiting]")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Without_scripts_what_is_ticked_is_added_up_by_a_button()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var (card, _) = await scene.SamsCardAsync();
        await scene.ShareAsync();
        var payment = await scene.PayCardAsync(card, new(2026, 12, 12), 6_050);
        var page = await scene.SignInAsync(javaScript: false);
        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/settle/payments/{payment.Id}");

        await page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Lunch bar") }).CheckAsync();
        await page.ClickAsync("button:text-is('Add up what is ticked')");
        await Assertions.Expect(page.Locator("[data-pick-left]")).ToHaveTextAsync("$18.50 of $60.50, $42.00 to go");
        await Assertions.Expect(page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Lunch bar") })).ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Bookshop") }).CheckAsync();
        await page.ClickAsync("button:text-is('It was the ticked ones')");

        await Assertions.Expect(page.Locator("[aria-labelledby=settled]")).ToContainTextAsync("Chosen by hand.");
    }
}
