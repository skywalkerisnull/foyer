using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>Zeroing out what came into an account and went straight out again, on a phone.</summary>
public sealed class StraightThroughJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Those_ticked_are_zeroed_out_in_one_tap_and_undone_in_another(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await ThroughAsync(scene, 7, 41_37, "ALEXANDRA M EXAMPLEThanks", "ONLINE D7217 Dentist");
        await ThroughAsync(scene, 9, 63_91, "ALEXANDRA M EXAMPLEPresent", "ONLINE D7220 Swimming");
        var page = await scene.SignInAsync(javaScript, phone: true);

        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transfers");
        var part = page.Locator("#straight");
        await Assertions.Expect(part).ToContainTextAsync("2 payments came in and went straight out again.");
        // Nothing but the amount says it, and the records end too soon to tell.
        foreach (var box in await part.GetByRole(AriaRole.Checkbox).AllAsync()) await Assertions.Expect(box).Not.ToBeCheckedAsync();
        await part.GetByRole(AriaRole.Button, new() { Name = "Tick all from ALEXANDRA M EXAMPLE" }).ClickAsync();
        await Assertions.Expect(part.GetByRole(AriaRole.Button, new() { Name = "Untick all from ALEXANDRA M EXAMPLE" })).ToBeVisibleAsync();
        foreach (var box in await part.GetByRole(AriaRole.Checkbox).AllAsync()) await Assertions.Expect(box).ToBeCheckedAsync();
        await Assertions.Expect(part).ToContainTextAsync(javaScript ? "Zero out 2 pairs, $105.28" : "Ticked at first: 2 pairs, $105.28");
        await TapsAsync(part, part.Locator("label.check", new() { Has = page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Dentist") }) }));
        await part.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("Swimming") }).UncheckAsync();
        await part.GetByRole(AriaRole.Button, new() { Name = javaScript ? "Zero out 1 pair, $41.37" : "Zero out the ticked ones" }).ClickAsync();

        // The one left is still there, and stays unticked.
        await Assertions.Expect(page.GetByText("1 pair zeroed out.")).ToBeVisibleAsync();
        await Assertions.Expect(part).ToContainTextAsync("1 payment came in and went straight out again.");
        await Assertions.Expect(part.GetByRole(AriaRole.Checkbox)).Not.ToBeCheckedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Undo", Exact = true }).ClickAsync();

        await Assertions.Expect(page.GetByText("Prospera won't link them again by itself.")).ToBeVisibleAsync();
        await Assertions.Expect(part).ToContainTextAsync("One of you undid it before");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_both_ends_come_later_one_tap_makes_two_transfers(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var (came, sent) = await ThroughAsync(scene, 7, 41_37, "ALEXANDRA M EXAMPLELifeline", "ONLINE D7217 Lifeline");
        await scene.Api.CallAsync<SetStraightThroughResponse>(HttpMethod.Post, "/prospera/v1/transfers:setStraightThrough",
            new SetStraightThroughRequest { Pairs = { new TransactionPair { OutId = sent.Id, InId = came.Id } } });
        var (own, pot) = (await scene.AddAccountAsync("Alexandra everyday", AccountKind.Transaction, 0), await scene.AddAccountAsync("Kids' pot", AccountKind.Savings, 0));
        await AddAsync(scene, own, 7, -41_37, "To joint");
        await AddAsync(scene, pot, 8, 41_37, "Deposit");
        var page = await scene.SignInAsync(javaScript, phone: true);

        await page.GotoAsync($"{scene.Host.BaseUrl}/prospera/transactions/{came.Id}");
        await Assertions.Expect(page.GetByText("Passed straight through").First).ToBeVisibleAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transfers");
        await Assertions.Expect(page.Locator("#unsure")).ToContainTextAsync("both ends are here, so these are two transfers.");
        await page.Locator("#unsure").GetByRole(AriaRole.Button, new() { Name = "Confirm both" }).ClickAsync();

        await Assertions.Expect(page.GetByText("2 transfers confirmed.")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#unsure")).ToHaveCountAsync(0);
    }

    /// <summary>Everything pressed here is as big as a finger, and a tick is pressed right to its corners: the row's link lies over the whole row, and must lie under it.</summary>
    private static async Task TapsAsync(ILocator part, ILocator tick)
    {
        foreach (var pressed in new[] { await part.Locator("label.check").AllAsync(), await part.GetByRole(AriaRole.Button).AllAsync() }.SelectMany(p => p))
        {
            if (!await pressed.IsVisibleAsync()) continue;
            var size = (await pressed.BoundingBoxAsync())!;
            Assert.True(size.Width >= 44 && size.Height >= 44, $"{size.Width} by {size.Height}: {await pressed.EvaluateAsync<string>("e => e.outerHTML")}");
        }
        var box = (await tick.BoundingBoxAsync())!;
        await tick.ClickAsync(new() { Position = new() { X = 2, Y = 2 } });
        await Assertions.Expect(tick.GetByRole(AriaRole.Checkbox)).Not.ToBeCheckedAsync();
        await tick.ClickAsync(new() { Position = new() { X = box.Width - 2, Y = box.Height - 2 } });
        await Assertions.Expect(tick.GetByRole(AriaRole.Checkbox)).ToBeCheckedAsync();
    }

    private static async Task<(Transaction Came, Transaction Sent)> ThroughAsync(Scene scene, int day, long cents, string came, string sent) =>
        (await AddAsync(scene, scene.Everyday, day, cents, came), await AddAsync(scene, scene.Everyday, day, -cents, sent));

    private static Task<Transaction> AddAsync(Scene scene, Account account, int day, long cents, string description) => scene.Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions",
        new CreateTransactionRequest { AccountId = account.Id, Date = Scene.Day(new(2026, 12, day)), AmountCents = cents, Description = description });
}
