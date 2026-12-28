using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>Answering once for transfers that say the same, and letting Prospera link what follows from an answer.</summary>
public sealed class LearntTransfersJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Money_from_sam_is_said_once_and_undone_together(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SamsCardAsync();
        Transaction last = null!;
        foreach (var day in new[] { 2, 9, 16 }) last = await AddAsync(scene, scene.Joint!, new(2026, 12, day), 65_000 + day, "Sam house");
        var page = await scene.SignInAsync(javaScript, phone);

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/transactions/{last.Id}/transfer");
        await page.GetByLabel("Came from").SelectOptionAsync(new SelectOptionValue { Label = "Sam's account, not in Prospera yet" });
        await Assertions.Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "And the 2 others that say the same" })).Not.ToBeCheckedAsync();
        await page.Locator(".alike summary").Last.ClickAsync();
        await Assertions.Expect(page.Locator(".alike .rows li").Filter(new() { Visible = true })).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "And the 2 others that say the same" }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Mark as a transfer" }).ClickAsync();

        await Assertions.Expect(page.GetByText("Marked as a transfer, with 2 others that say the same.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo the others" }).ClickAsync();
        await Assertions.Expect(page.GetByText("2 transfers undone.").First).ToBeVisibleAsync();

        // Its balance of zero isn't shown as one.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.GetByText("No transactions yet").Locator("visible=true").First).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_follows_from_an_answer_is_shown_before_it_is_linked(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        // The same amount twice in a day could pair two ways, so nothing links by itself. "Confirm all" and another account's link teach the words.
        var savings = await scene.AddAccountAsync("Rainy day", AccountKind.Savings, 0);
        foreach (var _ in new[] { 1, 2 })
        {
            await AddAsync(scene, scene.Everyday, new(2026, 12, 3), -5_000, "Put by");
            await AddAsync(scene, savings, new(2026, 12, 3), 5_000, "Put by");
        }

        await scene.Api.CallAsync<LinkTransferResponse>(HttpMethod.Post, "/prospera/v1/transfers", new LinkTransferRequest
        {
            OutId = (await AddAsync(scene, scene.Everyday, new(2026, 12, 10), -7_700, "Put by")).Id, InId = (await AddAsync(scene, savings, new(2026, 12, 10), 7_700, "Put by")).Id, OnlyThese = true,
        });
        var page = await scene.SignInAsync(javaScript, phone: true);

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transfers");
        await Assertions.Expect(page.Locator("#sure")).ToContainTextAsync("2 transfers Prospera is sure of");
        await page.GetByRole(AriaRole.Button, new() { Name = "Link the 2 Prospera is sure of" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Prospera linked 2 transfers from what you confirmed before.")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo them all" }).ClickAsync();

        await Assertions.Expect(page.GetByText("2 transfers undone. Prospera won't link them again by itself.")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#sure")).ToHaveCountAsync(0);
    }

    private static Task<Transaction> AddAsync(Scene scene, Account account, DateOnly day, long cents, string description) => scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions",
        new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(day), AmountCents = cents, Description = description });
}
