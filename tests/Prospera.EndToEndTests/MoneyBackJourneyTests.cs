using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using static Microsoft.Playwright.Assertions;

namespace Prospera.EndToEndTests;

/// <summary>A payment in is said to be a rebate in its row's menu, whose second step takes the first one's place: the menu stays open and the focus stays in it.</summary>
public sealed class MoneyBackJourneyTests(E2eFixture fixture)
{
    private const string Category = "Electricity and gas";

    /// <summary>Tabs enough to pass every category there is.</summary>
    private const int MostTabs = 80;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rebate_is_chosen_in_two_steps_with_a_way_back_by_pointer_and_by_keyboard(bool phone)
    {
        await using var scene = await Scene.StartAsync(fixture);
        foreach (var way in new[] { "pointer", "keyboard" }) await scene.SpendAsync(new(2026, 12, 23), 9_000, $"Energy scheme by {way}", "");
        var page = await scene.SignInAsync(phone: phone);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transactions?text=energy+scheme");

        await ChooseAsync("pointer", target => target.ClickAsync());
        await ChooseAsync("keyboard", async target =>
        {
            await TabToAsync(page, target);
            await page.Keyboard.PressAsync("Enter");
        });

        async Task ChooseAsync(string way, Func<ILocator, Task> press)
        {
            var row = page.Locator(".tx", new() { HasText = $"by {way}" });
            var (menu, open, choice) = (row.Locator(".tx-pop"), row.Locator(".tx-pop:popover-open"), row.Locator(".tx-cat"));
            var (refund, rebate, back) = (menu.Locator("a[href*='/refund']"), menu.Locator("a[href*='/rebate']"), menu.Locator(".tx-step a"));
            var question = menu.GetByText("Rebate on what?", new() { Exact = true });

            await press(choice);
            await Expect(open).ToBeVisibleAsync();
            await press(rebate);
            await ExpectSecondStepAsync();

            await press(back);
            await Expect(refund).ToBeFocusedAsync();
            await Expect(open).ToBeVisibleAsync();
            await Expect(rebate).ToBeVisibleAsync();
            await Expect(question).ToHaveCountAsync(0);

            await press(rebate);
            await ExpectSecondStepAsync();
            await press(menu.GetByRole(AriaRole.Button, new() { Name = Category, Exact = true }));

            await Expect(choice).ToHaveTextAsync($"Rebate, {Category}");
            await Expect(page.Locator(":popover-open")).ToHaveCountAsync(0);
            await Expect(choice).ToBeFocusedAsync();
            var saved = (await scene.Api.CallAsync<ListTransactionsResponse>(HttpMethod.Get, $"/prospera/v1/transactions?text={way}")).Transactions.Single();
            Assert.Equal((scene.Category(Category), MoneyBack.Rebate), (saved.CategoryId, saved.MoneyBack));

            async Task ExpectSecondStepAsync()
            {
                await Expect(back).ToBeFocusedAsync();
                await Expect(open).ToBeVisibleAsync();
                await Expect(question).ToBeInViewportAsync();
                // From the top, though the first step was scrolled down to its end.
                await Expect(menu.Locator(".tx-choices button").First).ToBeInViewportAsync();
                await Expect(rebate).ToHaveCountAsync(0);
            }
        }
    }

    /// <summary>Goes there as someone without a pointer does.</summary>
    private static async Task TabToAsync(IPage page, ILocator target)
    {
        await Expect(target).ToBeVisibleAsync();
        for (var i = 0; i < MostTabs && !await target.EvaluateAsync<bool>("el => el === document.activeElement"); i++) await page.Keyboard.PressAsync("Tab");
        await Expect(target).ToBeFocusedAsync();
    }
}
