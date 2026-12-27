using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>A browser saves the Excel files, and stays on the page.</summary>
public sealed class ExportJourneyTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Each_export_is_a_download(bool phone, bool javaScript)
    {
        await using var scene = await Scene.StartAsync(fixture);
        await scene.SetUpAsync();
        var page = await scene.SignInAsync(javaScript, phone);

        foreach (var (address, link, file) in new[]
        {
            ("/prospera/transactions?text=grocer", "Export to Excel", "transactions"), ($"/prospera/week?budget={scene.Alex.Id}&view=month", "Export to Excel", "budget"), ("/prospera/forecast", "Export to Excel", "forecast"), ("/prospera/goals", "Export to Excel", "goals"),
            ("/prospera/net-worth", "Export to Excel", "net-worth"), ("/prospera/accounts", "Export to Excel", "accounts"), ($"/prospera/accounts/{scene.Loan.Id}/interest", "Export to Excel", "loan-interest"), ("/prospera/export", "Export everything", "everything"),
        })
        {
            await page.GotoAsync(scene.Host.BaseUrl + address);
            if (address.StartsWith("/prospera/transactions", StringComparison.Ordinal)) await page.GetByRole(AriaRole.Button, new() { Name = "More for these transactions" }).ClickAsync();
            if (address.StartsWith("/prospera/accounts", StringComparison.Ordinal)) await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^More for (accounts|this check)$") }).ClickAsync();
            var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Link, new() { Name = link }).ClickAsync());

            Assert.Equal($"prospera-{file}-2026-12-25.xlsx", download.SuggestedFilename);
            Assert.Null(await download.FailureAsync());
            Assert.Equal(scene.Host.BaseUrl + address, page.Url);
            Assert.Equal(1, await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).CountAsync());
        }
    }
}
