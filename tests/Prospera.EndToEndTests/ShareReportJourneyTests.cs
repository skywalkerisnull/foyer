using Microsoft.Playwright;
using Prospera.Contracts.V1;

namespace Prospera.EndToEndTests;

/// <summary>nabtrade's report from the import page to the shares, and out again. Every row of it is invented.</summary>
public class ShareReportJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_report_is_checked_brought_in_and_taken_out(bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddAccountAsync("Index funds", AccountKind.Shares, 0);
        var page = await scene.SignInAsync(javaScript);
        await page.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Report(), javaScript);
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Check before bringing it in");
        await Assertions.Expect(page.Locator(".imp-into")).ToContainTextAsync("Into Index funds.");
        var kestrel = page.Locator(".rows > li", new() { HasText = "KSM" });
        await Assertions.Expect(kestrel).ToContainTextAsync("Ends at 150 units, as the report has.");

        // One is left out.
        await page.Locator(".rows > li", new() { HasText = "OGB" }).Locator("input[name=codes]").UncheckAsync();
        await page.ClickAsync("button:text-is('Bring them in')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Report brought in");
        await Assertions.Expect(page.Locator("main")).Not.ToContainTextAsync("OGB");
        var report = page.Url;
        await page.ClickAsync("a:text-is('See your shares')");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("KESTREL MINING LTD");

        await page.GotoAsync(report);
        await page.OpenPanelAsync("Take this report out", javaScript);
        await page.ClickAsync("#panel button:text-is('Take it out')");
        await Assertions.Expect(page.Locator("main h1")).ToHaveTextAsync("Report taken out");
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/shares");
        await Assertions.Expect(page.Locator("main")).Not.ToContainTextAsync("KESTREL MINING LTD");
    }

    [Fact]
    public async Task What_the_next_report_lacks_is_listed_and_a_new_code_waits_for_a_tick()
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.AddAccountAsync("Index funds", AccountKind.Shares, 0);
        var page = await scene.SignInAsync(true);
        await page.ChooseFileAsync(scene.Host.BaseUrl, Uploads.Report());
        await page.ClickAsync("button:text-is('Bring them in')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Report brought in");

        // OGB is called NEW now, as far as anyone can tell.
        var next = Uploads.Report("next.xls");
        for (var at = next.Buffer.AsSpan().IndexOf("OGB.ASX"u8); at >= 0; at = next.Buffer.AsSpan().IndexOf("OGB.ASX"u8)) "NEW.ASX"u8.CopyTo(next.Buffer.AsSpan(at));
        await page.ChooseFileAsync(scene.Host.BaseUrl, next);
        await Assertions.Expect(page.Locator("section[aria-labelledby=missing]")).ToContainTextAsync("OGB");
        var row = page.Locator("section[aria-labelledby=coming] .rows > li", new() { HasText = "NEW" });
        await Assertions.Expect(row).ToContainTextAsync("May be OGB under a new code");
        await Assertions.Expect(row.Locator("input[type=checkbox]")).Not.ToBeCheckedAsync();
        await row.Locator("input[type=checkbox]").CheckAsync();
        await page.ClickAsync("button:text-is('Bring them in')");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Report brought in");
    }
}
