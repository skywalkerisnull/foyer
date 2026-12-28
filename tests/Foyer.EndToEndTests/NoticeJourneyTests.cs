using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>Told something with no phone signed up: it's under the bell, and opening it takes it from there.</summary>
public class NoticeJourneyTests(Services services, Browser browser)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opened_from_the_list_its_page_comes_up_and_its_gone_from_the_bell(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "delta"], () => [new Alpha(), new Delta(new())], null);
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("h1")).ToBeVisibleAsync();
        await using (var scope = foyer.Of("delta").Services.CreateAsyncScope())
        {
            var (notifier, ct) = (scope.ServiceProvider.GetRequiredService<INotifier>(), TestContext.Current.CancellationToken);
            foreach (var to in await notifier.ListenersAsync("delta", Delta.Due, ct))
                await notifier.SendOnceAsync("delta", Delta.Due, to.Subject, "one", DateTimeOffset.UtcNow, new("Pasta is done", "Kitchen timer.", "/alpha/plan", "timer-1", "timer:1", "now"), ct);
        }

        await page.Locator(".tools a[href='/attention']").ClickAsync();
        await Expect(page.Locator("main .li")).ToContainTextAsync("Pasta is done");
        await Expect(page.Locator("main .li time")).ToBeVisibleAsync();
        if (script) await Expect(page.Locator(".tools a[href='/attention'] b")).ToContainTextAsync("1");
        var open = page.GetByRole(AriaRole.Button, new() { Name = "Open: Pasta is done", Exact = true });
        Assert.True((await open.BoundingBoxAsync())!.Height >= 44);
        await open.ClickAsync();
        await page.WaitForURLAsync("**/alpha/plan");
        await page.Locator(".tools a[href='/attention']").ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Nothing needs a look.");
        await Expect(page.Locator(".tools a[href='/attention'] b")).ToHaveCountAsync(0);
    }
}
