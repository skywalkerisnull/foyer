using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>"Send to my phone" from the menu, and what opens Foyer from outside: a tapped notification, or a link on a computer that has it installed.</summary>
public class PageSentJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private async Task<IPage> SignInAsync(Arrangement foyer, string username, BrowserNewContextOptions? options = null, string? before = null)
    {
        var context = await browser.Chromium.NewContextAsync(options ?? new() { ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        if (before is not null) await context.AddInitScriptAsync(before);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync(username);
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return page;
    }

    private static async Task PhoneAsync(Arrangement foyer, string endpoint, string label)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var owner = await db.People.SingleAsync(p => p.Subject == "alex", Ct);
        db.PushDevices.Add(new() { Id = Guid.CreateVersion7(), PersonId = owner.Id, IsAdult = true, Endpoint = endpoint, P256dh = "a", Auth = "b", Label = label, Enabled = true, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task From_the_menu_the_page_goes_to_the_other_device(bool script)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        // This computer has notifications on as well, as far as the page can tell.
        const string Mine = "https://fcm.googleapis.com/this-one", Phone = "https://web.push.apple.com/the-phone";
        var page = await SignInAsync(foyer, "alex", new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } },
            $"PushManager.prototype.getSubscription = async () => ({{ endpoint: '{Mine}' }});");
        await PhoneAsync(foyer, Mine, "Chrome on Windows");
        await PhoneAsync(foyer, Phone, "iPhone");
        await page.GotoAsync(new Uri(foyer.Address, "/calendar?view=month").ToString());
        if (script)
        {
            // The address changes under the page, and the row goes with it.
            await page.EvaluateAsync("() => history.replaceState(history.state, '', '/calendar?view=month&day=2030-01-05')");
        }

        await page.Locator("#me > summary").ClickAsync();
        await page.Locator("#send-this").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Send to my phone");
        var (here, there) = (page.Locator($".push-device[data-endpoint='{Mine}'] input"), page.Locator($".push-device[data-endpoint='{Phone}'] input"));
        await Expect(there).ToBeCheckedAsync();
        if (script)
        {
            await Expect(here).Not.ToBeCheckedAsync();
            await Expect(page.Locator($".push-device[data-endpoint='{Mine}']")).ToContainTextAsync("(this one)");
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Send to my phone" }).ClickAsync();
        await Expect(page.Locator("[role=status].note:not([hidden])")).ToContainTextAsync("Sent.");
        Assert.Equal(script ? [Phone] : new[] { Mine, Phone }, foyer.Pushes.Sent.Select(s => s.Endpoint).Order());
        Assert.All(foyer.Pushes.Sent, s => Assert.Equal(script ? "/calendar?view=month&day=2030-01-05" : "/calendar?view=month", s.Notice.Path));
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to the page" }).ClickAsync();
        await page.WaitForURLAsync("**/calendar?view=month*");
    }

    /// <summary>The signal goes between opening the page and pressing: it waits, says so, and goes once.</summary>
    [Fact]
    public async Task With_no_connection_it_waits_and_goes_later()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex");
        await PhoneAsync(foyer, "https://web.push.apple.com/the-phone", "iPhone");
        await page.GotoAsync(new Uri(foyer.Address, "/send?page=%2Falpha%2Fplan").ToString());
        await page.Context.SetOfflineAsync(true);
        await page.GetByRole(AriaRole.Button, new() { Name = "Send to my phone" }).ClickAsync();
        await Expect(page.Locator("[data-send-waits]")).ToBeVisibleAsync();
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 change to send");
        Assert.Empty(foyer.Pushes.Sent);
        await page.Context.SetOfflineAsync(false);
        await Expect(page.Locator("#sync-bar")).ToBeHiddenAsync(new() { Timeout = 30_000 });
        Assert.Equal("/alpha/plan", Assert.Single(foyer.Pushes.Sent).Notice.Path);
    }

    /// <summary>At the narrowest the menu and its page fit, and nothing of them wraps or is cut.</summary>
    [Fact]
    public async Task At_320_nothing_wraps_or_is_cut()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var page = await SignInAsync(foyer, "alex", new() { ViewportSize = new() { Width = 320, Height = 640 } });
        await SignInAsync(foyer, "sam");
        await PhoneAsync(foyer, "https://web.push.apple.com/one", "iPhone");
        await PhoneAsync(foyer, "https://web.push.apple.com/two", "iPad");
        await page.GotoAsync(new Uri(foyer.Address, "/alpha/plan").ToString());
        await page.Locator("#me > summary").ClickAsync();
        var row = page.Locator("#send-this");
        await Expect(row).ToBeVisibleAsync();
        Assert.Equal(1, await row.Locator("span").EvaluateAsync<int>("e => e.getClientRects().length"));
        Assert.True((await row.BoundingBoxAsync())!.Height >= 44);
        Assert.Equal((await page.Locator("#me a.row[href='/people']").BoundingBoxAsync())!.Height, (await row.BoundingBoxAsync())!.Height);
        await row.ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Send to my phone");
        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth && document.getElementById('main').scrollWidth <= document.getElementById('main').clientWidth"));
        foreach (var button in await page.Locator("#send-page button").AllAsync()) Assert.True((await button.BoundingBoxAsync())!.Height is >= 44 and < 60);
    }

    /// <summary>
    /// The worker as it is, and after it what a test needs: a way to tap a notification, as no test can reach a real one. Only a real tap may focus a window or open one, so those two are made to
    /// answer as a phone would: "focus" and "move" can be made to refuse. What opens a new window is kept for the test to read.
    /// </summary>
    private sealed class Tapping : IStartupFilter
    {
        private const string Hook = """

            ;(() => {
              const opened = [], refuses = new Set(), navigate = WindowClient.prototype.navigate;
              WindowClient.prototype.focus = async function () { if (refuses.has('focus')) throw new DOMException('no', 'InvalidAccessError'); return this; };
              WindowClient.prototype.navigate = function (url) { return refuses.has('move') ? Promise.reject(new TypeError('no')) : navigate.call(this, url); };
              Object.defineProperty(self.clients, 'openWindow', { value: async (url) => { opened.push(url); return null; } });
              self.addEventListener('message', (message) => {
                if (!message.data?.tap) return;
                refuses.clear();
                for (const what of message.data.refuses) refuses.add(what);
                const event = new ExtendableEvent('notificationclick'), waits = [];
                Object.defineProperty(event, 'notification', { value: { close() {}, data: { url: message.data.tap, key: null } } });
                event.waitUntil = (work) => { waits.push(work); };
                self.dispatchEvent(event);
                message.waitUntil(Promise.all(waits).then(() => message.ports[0].postMessage(opened)));
              });
            })();
            """;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, go) =>
            {
                if (context.Request.Path != "/sw.js")
                {
                    await go(context);
                    return;
                }

                context.Request.Headers.Remove("Accept-Encoding");
                var (real, kept) = (context.Response.Body, new MemoryStream());
                context.Response.Body = kept;
                await go(context);
                context.Response.Body = real;
                context.Response.ContentLength = null;
                await real.WriteAsync(kept.ToArray());
                await real.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Hook));
            });
            next(app);
        };
    }

    private async Task<Arrangement> TappedAsync() => await Arrangement.StartAsync(services, false, null, null, s => s.AddSingleton<IStartupFilter, Tapping>());

    /// <summary>Taps one that opens this address.</summary>
    private static async Task TapAsync(IPage page, string url, params string[] refuses)
    {
        try
        {
            await page.EvaluateAsync("""
        async ([url, ...refuses]) => {
          const { port1, port2 } = new MessageChannel();
          const answer = new Promise((resolve) => { port1.onmessage = (e) => { sessionStorage.setItem('opened', JSON.stringify(e.data)); resolve(); }; });
          (await navigator.serviceWorker.ready).active.postMessage({ tap: url, refuses }, [port2]);
          // The page may go before it's told.
          await Promise.race([answer, new Promise((resolve) => setTimeout(resolve, 100))]);
        }
        """, (string[])[url, .. refuses]);
        }
        catch (PlaywrightException gone) when (gone.Message.Contains("context was destroyed", StringComparison.Ordinal))
        {
            // The page went before it could say so, which the test sees for itself.
        }
    }

    private static async Task ReadyAsync(IPage page)
    {
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
    }

    private static Task OpenedAsync(IPage page, string url) => page.WaitForFunctionAsync("(url) => JSON.parse(sessionStorage.getItem('opened') ?? '[]').at(-1) === url", url);

    /// <summary>A page whose scripts are another build's, or haven't woken: it never answers.</summary>
    private static Task SilentAsync(IPage page) => page.EvaluateAsync("() => { MessagePort.prototype.postMessage = () => {}; window.foyer.open = () => 'no'; }");

    [Fact]
    public async Task A_tapped_notification_opens_its_page_in_the_open_window()
    {
        await using var foyer = await TappedAsync();
        var page = await SignInAsync(foyer, "alex");
        await ReadyAsync(page);
        // On another page already.
        await page.GotoAsync(new Uri(foyer.Address, "/people").ToString());
        await TapAsync(page, "/alpha/plan");
        await page.WaitForURLAsync("**/alpha/plan");
        // On that very page: it's left as it is.
        await page.EvaluateAsync("() => { window.same = true; }");
        await TapAsync(page, "/alpha/plan");
        await page.WaitForTimeoutAsync(300);
        Assert.True(await page.EvaluateAsync<bool>("() => window.same === true"));
        // One that doesn't answer is taken there.
        await SilentAsync(page);
        await TapAsync(page, "/calendar");
        await page.WaitForURLAsync("**/calendar");
        Assert.True(await page.EvaluateAsync<bool>("() => JSON.parse(sessionStorage.getItem('opened') ?? '[]').length === 0"));

        // A window that can't be focused, or can't be moved, as an iPhone's asleep may not be: a new one.
        await TapAsync(page, "/people", "focus");
        await OpenedAsync(page, new Uri(foyer.Address, "/people").ToString());
        await page.EvaluateAsync("() => { window.foyer.open = () => 'no'; }");
        await TapAsync(page, "/weather", "move");
        await OpenedAsync(page, new Uri(foyer.Address, "/weather").ToString());
        Assert.EndsWith("/calendar", page.Url);
    }

    /// <summary>Something half typed isn't lost to a tap or a link: it asks, and does as it's told.</summary>
    [Fact]
    public async Task Half_done_it_asks_first()
    {
        await using var foyer = await TappedAsync();
        // A page that isn't installed is never launched, so this stands in for the browser's own queue.
        var page = await SignInAsync(foyer, "alex", null, "Object.defineProperty(window, 'launchQueue', { value: { setConsumer(f) { f({ targetURL: location.origin + '/people' }); window.launch = (at) => f({ targetURL: new URL(at, location.origin).href }); } } });");
        await ReadyAsync(page);
        var (bar, typed) = (page.Locator("#go-bar"), page.Locator("#main input[name=q]"));
        // How the page came to be opened isn't a link to follow again.
        Assert.Equal("/", new Uri(page.Url).AbsolutePath);

        await page.GotoAsync(new Uri(foyer.Address, "/search").ToString());
        await typed.FillAsync("half a word");
        await TapAsync(page, "/alpha/plan");
        await Expect(bar).ToBeVisibleAsync();
        await bar.GetByRole(AriaRole.Button, new() { Name = "Stay here" }).ClickAsync();
        await Expect(bar).ToBeHiddenAsync();
        await Expect(typed).ToHaveValueAsync("half a word");
        Assert.EndsWith("/search", page.Url);

        await page.EvaluateAsync("() => window.launch('/alpha/plan')");
        await Expect(bar).ToBeVisibleAsync();
        await page.WaitForTimeoutAsync(1500);
        await Expect(typed).ToHaveValueAsync("half a word");
        await bar.GetByRole(AriaRole.Button, new() { Name = "Open it" }).ClickAsync();
        await page.WaitForURLAsync("**/alpha/plan");

        // Nothing half done: straight there. Foyer's own icon only brings back what was open.
        await page.EvaluateAsync("() => window.launch('/')");
        await page.WaitForTimeoutAsync(300);
        Assert.EndsWith("/alpha/plan", page.Url);
        await page.EvaluateAsync("() => window.launch('/calendar')");
        await page.WaitForURLAsync("**/calendar");
        // Never another site's.
        Assert.Equal("no", await page.EvaluateAsync<string>("() => foyer.open('https://elsewhere.example/')"));

        // Over an open sheet, where what's outside can't be pressed.
        await page.EvaluateAsync("() => { const d = document.createElement('dialog'); d.id = 'sheet'; d.textContent = 'A sheet'; document.getElementById('main').append(d); d.showModal(); window.launch('/people'); }");
        await Expect(page.Locator("#sheet #go-bar")).ToBeVisibleAsync();
        // The sheet goes, and what was asked is still there to answer.
        await page.EvaluateAsync("() => document.getElementById('sheet').remove()");
        await Expect(bar).ToBeVisibleAsync();
        await bar.GetByRole(AriaRole.Button, new() { Name = "Open it" }).ClickAsync();
        await page.WaitForURLAsync("**/people");
    }
}
