using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>From three months of transactions to a budget that says what is safe to spend.</summary>
public sealed partial class BudgetJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task A_budget_is_set_up_and_kept(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript, phone);

        // A pay and a bill are found, and accepted as they are.
        foreach (var (label, name) in new[] { ("Add as income", "Employer Pay"), ("Add as a bill", "Power Company") })
        {
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/recurring");
            await page.OpenPanelAsync("Look", javaScript);
            await page.GetByRole(AriaRole.Link, new() { Name = $"{label}: {name}" }).ClickAsync();
            var form = page.Locator("form[action^='/prospera/recurring/add']");
            await Assertions.Expect(form.GetByLabel("Name", new() { Exact = true })).ToHaveValueAsync(name);
            await form.GetByRole(AriaRole.Button, new() { NameRegex = AddButton() }).ClickAsync();
            await Assertions.Expect(Added(page, javaScript)).ToBeVisibleAsync();
            await page.GotoAsync(scene.Host.BaseUrl + "/prospera/recurring?show=all");
            await Assertions.Expect(page.Locator("main .row-name", new() { HasText = name }).First).ToBeVisibleAsync();
        }

        // Every envelope at once.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/week?budget=" + scene.Alex.Id);
        await page.OpenPanelAsync("Start from what you spend", javaScript);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add the ticked envelopes" }).ClickAsync();
        var groceries = page.Locator(".envs > li", new() { Has = page.GetByRole(AriaRole.Link, new() { Name = "Groceries", Exact = true }) });
        await Assertions.Expect(groceries).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "Electricity and gas", Exact = true })).ToBeVisibleAsync();
        var week = page.Url;
        var before = await SafeAsync(page);

        // A bill that no envelope covers comes straight off what is safe to spend. Pay is due today and counts from tomorrow, so the bill is due before it.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/recurring/add?kind=bill");
        var bill = page.Locator("form[action^='/prospera/recurring/add']");
        await bill.GetByLabel("Name", new() { Exact = true }).FillAsync("Car insurance");
        await bill.GetByLabel("Paid from").SelectOptionAsync(new SelectOptionValue { Label = "Everyday" });
        await bill.Locator("[name=category_id]").SelectOptionAsync(new SelectOptionValue { Label = "Insurance" });
        await bill.GetByLabel("Amount each time").FillAsync("200");
        await bill.GetByLabel("Next due").FillAsync("2026-12-25");
        await bill.GetByLabel("Text on the statement").FillAsync("CAR INSURER");
        await bill.GetByRole(AriaRole.Button, new() { NameRegex = AddButton() }).ClickAsync();
        await Assertions.Expect(page.Locator(".notice", new() { HasText = "Added." }).Or(page.Locator("#prospera-said", new() { HasText = "Added." })).First).ToBeVisibleAsync();
        await page.GotoAsync(week);
        Assert.Equal(before - 200m, await SafeAsync(page));

        // A big shop is imported, and sorted by the rule: the week's groceries are over.
        await page.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Csv("Date,Description,Amount\n25/12/2026,Corner Grocer feast,-400.00\n"), javaScript);
        await page.ChooseAccountAsync("Everyday");
        await page.ClickAsync("button:text-is('Import ticked rows')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Imported");
        await page.GotoAsync(week);
        await Assertions.Expect(groceries.Locator(".row-end")).ToContainTextAsync("Over by $400.00");

        // Some of it was presents.
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/transactions?text=feast");
        var shop = page.Locator(".tx", new() { HasText = "feast" });
        await shop.Locator(".tx-cat").ClickAsync();
        if (!javaScript) await shop.GetByRole(AriaRole.Link, new() { Name = "Choose on its own page" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { NameRegex = SplitLink() }).ClickAsync();
        foreach (var (part, amount, category) in new[] { (0, "300", "Groceries"), (1, "100", "Gifts") })
        {
            var row = page.Locator(".split-part").Nth(part);
            await row.GetByLabel("Amount").FillAsync(amount);
            await row.GetByLabel("Category").SelectOptionAsync(new SelectOptionValue { Label = category });
        }
        await page.ClickAsync("button:text-is('Save split')");
        await Assertions.Expect(page.Locator(".tx", new() { HasText = "feast" }).Locator(".tx-is")).ToContainTextAsync("Gifts");
        await page.GotoAsync(week);
        await Assertions.Expect(groceries.Locator(".row-end")).ToContainTextAsync("Over by $300.00");

        // Money is moved to cover the rest. The form already says how much, and where to.
        await page.OpenPanelAsync("Groceries", javaScript);
        await page.Locator("a[href^='/prospera/week/envelopes/'][href*='/move']").ClickAsync();
        var move = page.Locator("form[action*='/move']");
        await Assertions.Expect(move.GetByLabel("Amount")).ToHaveValueAsync("300.00");
        await move.GetByLabel("From").SelectOptionAsync(new SelectOptionValue { Index = await move.GetByLabel("From").Locator("option").CountAsync() - 1 });
        await move.GetByRole(AriaRole.Button, new() { Name = "Move money" }).ClickAsync();
        // With scripts the panel closes and the page under it has the new figure already.
        if (!javaScript) await page.GotoAsync(week);
        await Assertions.Expect(groceries.Locator(".row-end")).ToContainTextAsync("$0.00 left");
    }

    /// <summary>What says it was added: words over the page, or on it without scripts.</summary>
    private static ILocator Added(IPage page, bool javaScript) => page.Locator(javaScript ? "#prospera-said" : ".notice", new() { HasText = "Added." });

    private static async Task<decimal> SafeAsync(IPage page)
    {
        await Assertions.Expect(page.Locator(".lead-says")).ToContainTextAsync("safe to spend");
        return decimal.Parse(Amount().Match(await page.Locator(".lead-figure").InnerTextAsync()).Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("^Add (a bill|income)$")]
    private static partial Regex AddButton();

    [GeneratedRegex("^Split")]
    private static partial Regex SplitLink();

    [GeneratedRegex(@"[\d,]+\.\d\d")]
    private static partial Regex Amount();
}
