using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Dropping a bank file on the import page. A browser can't be made to drag a file, so the events are sent to the page.</summary>
public class DropTests(E2eFixture fixture)
{
    private const string Send = """
        ([type, name, text]) => {
            const data = new DataTransfer();
            if (name) data.items.add(new File([text], name)); else data.setData('text/plain', text);
            document.querySelector('main h1').dispatchEvent(new DragEvent(type, { bubbles: true, cancelable: true, dataTransfer: data }));
        }
        """;

    private const string Rows = "Date,Description,Amount\n03/02/2026,Invented Grocer,-20.00\n";

    private async Task<IPage> ImportPageAsync()
    {
        var page = await fixture.SignInAsync("alex-drop");
        await page.GotoAsync(fixture.BaseUrl + "/prospera/import");
        return page;
    }

    private static Task SendAsync(IPage page, string type, string name, string text = Rows) => page.EvaluateAsync(Send, new[] { type, name, text });

    [Fact]
    public async Task A_dropped_file_uploads_with_nothing_pressed()
    {
        var page = await ImportPageAsync();
        var form = page.Locator("form[data-drop]");

        await SendAsync(page, "dragenter", "bank.csv");
        await Assertions.Expect(form).ToContainClassAsync("is-over");
        await Assertions.Expect(page.Locator(".drop-over")).ToBeVisibleAsync();
        await SendAsync(page, "dragleave", "bank.csv");
        await Assertions.Expect(form).Not.ToContainClassAsync("is-over");
        await SendAsync(page, "dragenter", "", "just some words");
        await Assertions.Expect(form).Not.ToContainClassAsync("is-over");

        await SendAsync(page, "drop", "bank.csv");
        await page.WaitForURLAsync("**/import/*-*");
    }

    [Fact]
    public async Task The_wrong_kind_of_file_is_refused_where_it_was_dropped()
    {
        var page = await ImportPageAsync();

        await SendAsync(page, "drop", "statement.pdf");

        await Assertions.Expect(page.Locator("[data-drop-error]")).ToContainTextAsync("Use CSV, OFX or QIF.");
        Assert.EndsWith("/prospera/import", page.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_server_refuses_is_said_there_and_another_can_be_tried()
    {
        var page = await ImportPageAsync();

        await SendAsync(page, "drop", "bank.csv", "%PDF\u0000\u0001");
        await Assertions.Expect(page.Locator("[data-drop-error]")).ToContainTextAsync("Use CSV, OFX or QIF.");
        await Assertions.Expect(page.Locator("input[name=content]")).ToBeEnabledAsync();

        await SendAsync(page, "drop", "bank.csv");
        await page.WaitForURLAsync("**/import/*-*");
    }
}
