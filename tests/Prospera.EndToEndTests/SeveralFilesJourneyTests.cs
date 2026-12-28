using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Several bank files at once: dropped, answered once, imported together and removed together. Every row is invented.</summary>
public partial class SeveralFilesJourneyTests(E2eFixture fixture)
{
    private const string Header = "Date,Amount,Account Number,,Transaction Type,Transaction Details,Balance,Category,Merchant Name,Processed On\n";
    private const string Late = Header + "10 Apr 26,-12.30,111122223,,EFTPOS,Fruit stall,162.60,Groceries,,10 Apr 26\n04 Mar 26,-5.10,111122223,,EFTPOS,Coffee cart,174.90,Shopping,,04 Mar 26\n";
    private const string Early = Header + "04 Mar 26,-5.10,111122223,,EFTPOS,Coffee cart,174.90,Shopping,,04 Mar 26\n03 Mar 26,-20.00,111122223,,EFTPOS,Corner store,180.00,Groceries,,03 Mar 26\n";

    private const string Drop = """
        files => {
            const data = new DataTransfer();
            for (const [name, text] of files) data.items.add(new File([text], name));
            document.querySelector('main h1').dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: data }));
        }
        """;

    [Fact]
    public async Task Files_dropped_together_become_one_account_and_can_all_be_taken_out_again()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync();
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/import");

        // One is no bank file: it is named, and the others are ready.
        await page.EvaluateAsync(Drop, new[] { new[] { "late.csv", Late }, ["holiday.pdf", "x"], ["early.csv", Early] });
        await Assertions.Expect(page.Locator("[data-drop-error]")).ToContainTextAsync("holiday.pdf: That isn’t a bank file.");
        await page.ClickAsync("[data-drop-next]");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Check before importing");
        var account = page.Locator(".imp-account");
        await Assertions.Expect(account).ToHaveCountAsync(1);
        await Assertions.Expect(account.Locator(".sums").First).ToContainTextAsync("$162.60");

        await AnswerAndImportAsync(page);

        await Assertions.Expect(page.Locator("#together")).ToHaveTextAsync("Imported together");
        await page.ClickAsync("a:text-is('Remove all of these files')");
        await page.ClickAsync("dialog button:text-is('Remove them all')");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/prospera/import");
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/accounts");
        await Assertions.Expect(page.Locator("main")).Not.ToContainTextAsync("Fruit money");
    }

    [Fact]
    public async Task It_works_without_scripts()
    {
        await using var scene = await Scene.StartAsync(fixture);
        var page = await scene.SignInAsync(javaScript: false);
        await page.GotoAsync(scene.Host.BaseUrl + "/prospera/import");
        await page.Locator("input[name=content]").SetInputFilesAsync([Uploads.Csv(Late, "late.csv"), Uploads.Csv(Early, "early.csv"), Uploads.Csv("%PDF\0", "broken.csv")]);
        await page.ClickAsync("button:text-is('Upload')");
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync("broken.csv: The file isn't a bank file");
        await page.ClickAsync("[data-drop-next]");

        await AnswerAndImportAsync(page);

        await Assertions.Expect(page.Locator("#together")).ToHaveTextAsync("Imported together");
    }

    private static async Task AnswerAndImportAsync(IPage page)
    {
        // The household's accounts have no last digits, so any could be it: nothing is chosen until someone says.
        await Assertions.Expect(page.Locator("select[name^=into_]")).ToHaveValueAsync("");
        await page.Locator("select[name^=into_]").SelectOptionAsync("new");
        await page.Locator("input[name^=name_]").FillAsync("Fruit money");
        await page.ClickAsync("button:text-is('Add the accounts and import')");
        await Assertions.Expect(page.Locator(".notice--error")).ToContainTextAsync("Say whose Fruit money is.");
        await Assertions.Expect(page.Locator("input[name^=name_]")).ToHaveValueAsync("Fruit money");
        await page.Locator("input[name^=owners_]").First.CheckAsync();
        await page.ClickAsync("button:text-is('Add the accounts and import')");
        await page.WaitForURLAsync(Done());
    }

    [GeneratedRegex("/prospera/import/[0-9a-f-]{36}$")]
    private static partial Regex Done();
}
