using Microsoft.Playwright;
using Prospera.Contracts.V1;
using Prospera.IntegrationTests;
using Prospera.UnitTests.Feeds;

namespace Prospera.EndToEndTests;

/// <summary>A bank connected on a phone, its first fetch looked through, and the same account moved to another company. Both companies are invented.</summary>
public sealed class BankFeedJourneyTests(E2eFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // without scripts every panel is a page
    public async Task A_bank_is_connected_looked_through_and_moved_to_another_company(bool javaScript)
    {
        StandInProvider first = new(), second = new("other", "Other company");
        await using var scene = await Scene.StartAsync(fixture, [first, second]);
        var ours = await scene.AddAccountAsync("Bills account", AccountKind.Transaction, 0, "4321");
        first.Accounts["acc-1"] = ("Everyday Example", "00114321", 200_00);
        first.Settled["acc-1"] = [new("p-1", new(2026, 12, 20), 250_00, true, "Transfer in"), new("p-2", new(2026, 12, 21), 50_00, false, "Corner Grocer", "FOOD_AND_DRINK_GROCERIES")];
        var page = await scene.SignInAsync(javaScript, phone: true);
        var feeds = scene.Host.BaseUrl + "/prospera/bank-feeds";

        await page.GotoAsync(feeds);
        await Assertions.Expect(page.Locator("#main")).ToContainTextAsync("No bank connected");
        await ConnectAsync("Stand-in", "mistyped");
        await Assertions.Expect(page.GetByLabel("Token")).ToHaveValueAsync("");
        await Assertions.Expect(page.GetByLabel("Customer number")).ToHaveValueAsync("7");
        await page.GetByLabel("Token").FillAsync(StandInProvider.Token);
        await page.ClickAsync("button:text-is('Connect Stand-in')");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Stand-in", Exact = true })).ToBeVisibleAsync();

        // The bank's account is recognised by its number, and one tap matches it.
        await FetchedAsync();
        await Assertions.Expect(page.Locator("[data-feed-account]")).ToContainTextAsync("It looks like Bills account");
        await page.GetByRole(AriaRole.Button, new() { Name = "Bills account" }).ClickAsync();
        await Assertions.Expect(page.Locator("[data-feed-account]")).ToContainTextAsync("Goes into Bills account");
        await FetchedAsync();
        await SaveAsync("$250.00 came in: Transfer in", "$50.00 went out: Corner Grocer", "You have $200.00", "The same as the bank has now");
        Assert.Equal([-50_00, 250_00], (await HereAsync()).Select(t => t.AmountCents));

        // The other company has the account by other ids and words, and a payment more.
        second.Accounts["other-9"] = ("Everyday", "00114321", 190_00);
        second.Settled["other-9"] = [new("z-1", new(2026, 12, 20), 250_00, true, "TRANSFER IN"), new("z-2", new(2026, 12, 21), 50_00, false, "CORNER GROCER"), new("z-3", new(2026, 12, 23), 10_00, false, "Bus", "Public transit")];
        await page.GotoAsync(feeds);
        await ConnectAsync("Other company", StandInProvider.Token);
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Other company", Exact = true })).ToBeVisibleAsync();
        await FetchedAsync();
        var (before, after) = (page.Locator("[data-feed]").Nth(0), page.Locator("[data-feed]").Nth(1));
        await Assertions.Expect(after).ToContainTextAsync("It would carry on from here, and the way it’s fetched now would stop.");
        await after.Locator("form[action$='/match'] button[type=submit]").ClickAsync();
        await Assertions.Expect(after).ToContainTextAsync("Goes into Bills account");
        await Assertions.Expect(before).Not.ToContainTextAsync("Goes into");
        await FetchedAsync();
        await SaveAsync();
        Assert.Equal([-10_00, -50_00, 250_00], (await HereAsync()).Select(t => t.AmountCents));

        // What the bank feed calls the fare is offered, and one tap takes it. A rule sorts the shop, so nothing is said of that.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transactions");
        await Assertions.Expect(page.Locator(".tx-may")).ToHaveCountAsync(1);
        if (Environment.GetEnvironmentVariable("PROSPERA_SHOT") is { } shot) await page.ScreenshotAsync(new() { Path = $"{shot}-{javaScript}.png" });
        Assert.False(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > document.documentElement.clientWidth"));
        Assert.True((await page.Locator(".tx-may button").BoundingBoxAsync())!.Height >= 44);
        await page.GetByRole(AriaRole.Button, new() { Name = "Put Bus in Public transport" }).ClickAsync();
        await Assertions.Expect(page.Locator(".tx-may")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("li.tx", new() { HasText = "Bus" }).Locator(".tx-cat")).ToContainTextAsync("Public transport");

        async Task ConnectAsync(string company, string token)
        {
            await page.OpenPanelAsync("Add a connection", javaScript);
            await page.OpenPanelAsync(company, javaScript);
            await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Before you connect" })).ToBeVisibleAsync();
            await page.GetByLabel("Customer number").FillAsync("7");
            await page.GetByLabel("Token").FillAsync(token);
            await page.ClickAsync($"button:text-is('Connect {company}')");
        }

        // The server's round goes when it is told to here.
        async Task FetchedAsync()
        {
            await scene.Host.Services.FetchDueAsync(Ct);
            await page.GotoAsync(feeds);
        }

        async Task SaveAsync(params string[] said)
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Look through" }).ClickAsync();
            await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Look through what was fetched");
            foreach (var words in said) await Assertions.Expect(page.Locator("#main")).ToContainTextAsync(words);
            await page.ClickAsync("button:text-is('Save ticked rows')");
            await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        }

        async Task<IReadOnlyList<Transaction>> HereAsync() =>
            (await scene.Api.CallAsync<ListTransactionsResponse>(HttpMethod.Get, $"/prospera/v1/transactions?account_id={ours.Id}")).Transactions;
    }
}
