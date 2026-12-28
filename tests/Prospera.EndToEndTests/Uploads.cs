using System.Text;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Uploading on the import page, as a person does it.</summary>
internal static class Uploads
{
    public static FilePayload Csv(string text, string name = "bank.csv") => new() { Name = name, MimeType = "text/csv", Buffer = Encoding.UTF8.GetBytes(text) };

    /// <summary>The invented report in nabtrade's layout.</summary>
    public static FilePayload Report(string name = "nabtrade.xls") =>
        new() { Name = name, MimeType = "application/vnd.ms-excel", Buffer = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Holdings", "Samples", "nabtrade-invented.xls")) };

    /// <summary>Chooses a file on /import and waits for its page. With scripts it goes by itself.</summary>
    public static async Task ChooseFileAsync(this IPage page, string baseUrl, FilePayload file, bool javaScript = true)
    {
        await page.GotoAsync(baseUrl + "/prospera/import");
        await page.Locator("input[name=content]").SetInputFilesAsync(file);
        if (!javaScript) await page.ClickAsync("button:text-is('Upload')");
        // A bank file's page, or a report of shares'.
        await page.WaitForURLAsync(new System.Text.RegularExpressions.Regex("/import/(shares/)?[0-9a-f-]{36}"));
    }

    /// <summary>Answers "which account is this file from?".</summary>
    public static async Task ChooseAccountAsync(this IPage page, string account)
    {
        await page.Locator("button.account-pick", new() { Has = page.Locator("strong", new() { HasTextString = account }) }).ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Check before importing");
    }
}
