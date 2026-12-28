using Microsoft.Playwright;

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
}
