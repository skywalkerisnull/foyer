using Feeding.Module.Tests;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

[assembly: AssemblyFixture(typeof(Feeding.Module.EndToEndTests.Browsers))]

namespace Feeding.Module.EndToEndTests;

/// <summary>One Chromium for a whole run.</summary>
public sealed class Browsers : IAsyncLifetime
{
    private readonly BrowserServer server = new();
    private IPlaywright playwright = null!;
    public IBrowser Chromium { get; private set; } = null!;

    /// <summary>The nearest there is here to an iPhone's. Only for what's asked of it: most is tested in the one.</summary>
    public Task<IBrowser> WebKitAsync() => server.ConnectAsync(playwright.Webkit);

    public async ValueTask InitializeAsync()
    {
        await server.StartAsync();
        playwright = await Playwright.CreateAsync();
        Chromium = await server.ConnectAsync(playwright.Chromium);
    }

    public async ValueTask DisposeAsync()
    {
        playwright?.Dispose();
        await server.DisposeAsync();
    }
}

/// <summary>Someone signed in, on a phone or a desktop. Whatever the browser complains of is kept, and fails the test at the end.</summary>
public sealed class Visit : IAsyncDisposable
{
    private readonly List<string> problems = [];
    public IPage Page { get; private init; } = null!;

    /// <summary>The server is stopped on purpose: the browser saying so isn't a fault.</summary>
    public bool Away { get; set; }

    /// <summary>Part of an address that's meant to fail: the browser saying so isn't a fault.</summary>
    public string? Failing { get; set; }

    public static async Task<Visit> StartAsync(Browsers browsers, FeedingApp app, bool script, int width, bool dark, DateTime? clock = null, bool worker = true)
    {
        var context = await browsers.Chromium.NewContextAsync(new()
        {
            JavaScriptEnabled = script, ViewportSize = new() { Width = width, Height = 844 }, ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light,
            // Once the page's worker has taken over, which is at no set moment, RouteAsync may not see what's sent.
            ServiceWorkers = worker ? ServiceWorkerPolicy.Allow : ServiceWorkerPolicy.Block,
        });
        context.SetDefaultTimeout(6_000);
        // Until a view transition ends, the mouse reaches its picture of the page and not the page; and as it begins nothing is animated yet.
        await context.AddInitScriptAsync("""
            window.changing = 0;
            const start = Document.prototype.startViewTransition;
            if (start) Document.prototype.startViewTransition = function (...a) {
              const t = start.apply(this, a), done = () => { window.changing--; };
              window.changing++;
              t.finished.then(done, done);
              return t;
            };
            """);
        if (clock is { } at) await context.Clock.InstallAsync(new() { TimeDate = at });
        var visit = new Visit { Page = await context.NewPageAsync() };
        visit.Page.PageError += (_, e) => visit.problems.Add(e);
        await visit.Page.GotoAsync(app.Address + "feeding/today");
        await visit.Page.Locator("input[name=username]").FillAsync("sam");
        await visit.Page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(visit.Page.Locator("#today")).ToBeVisibleAsync();
        // It's there to be seen before the scripts that make its links open a sheet, and count from its times.
        await visit.Page.WaitForLoadStateAsync();
        visit.Page.Console += (_, m) => { if (m.Type == "error" && !(visit.Failing is { } failing && (m.Location.Contains(failing, StringComparison.Ordinal) || m.Text.Contains($" from {failing},", StringComparison.Ordinal))) && !(visit.Away && (m.Text.Contains("ERR_", StringComparison.Ordinal) || m.Text.StartsWith("Failed to load resource", StringComparison.Ordinal) || m.Text.StartsWith("htmx:sendError", StringComparison.Ordinal) || m.Text.StartsWith("htmx:timeout", StringComparison.Ordinal) || m.Text.StartsWith("htmx:afterRequest", StringComparison.Ordinal) || CutOff(m.Text)))) visit.problems.Add($"{m.Text} {m.Location}"); };
        return visit;
    }

    /// <summary>
    /// The live connection takes two requests, and a server that's closing between them no longer knows the one it began, or hangs up on the second. And the bell's number is asked for after the page is there: a server that's closing takes that,
    /// but no longer the one it then makes to itself.
    /// </summary>
    private static bool CutOff(string said) =>
        said.StartsWith("Response Status Error Code 500 from /attention/count", StringComparison.Ordinal) ||
        said.StartsWith("WebSocket connection to 'ws://", StringComparison.Ordinal) && said.Contains("/feeding/hubs/live?", StringComparison.Ordinal)
            && (said.EndsWith("Unexpected response code: 404", StringComparison.Ordinal) || said.EndsWith("Connection closed before receiving a handshake response", StringComparison.Ordinal));

    /// <summary>Waits until the page would hear of a change.</summary>
    public Task ListeningAsync() => Expect(Page.Locator("html")).ToHaveAttributeAsync("data-feeding-live", "on");

    /// <summary>Nothing runs off the side, and nothing to press is too small for a thumb. Keeps a picture when FEEDING_SHOTS names a folder.</summary>
    public async Task LooksRightAsync(string name)
    {
        // Not a page whose styles are still on their way: asked of the browser, as a page with its scripts off can't be asked twice.
        await Page.WaitForLoadStateAsync(LoadState.Load);
        // Nor one half way through changing into the next. What marks a new entry goes on for eight seconds, and moves nothing.
        await Page.WaitForFunctionAsync("() => !window.changing && !document.getAnimations().some(a => a.playState === 'running' && !['fd-gone', 'fd-fade'].includes(a.animationName))");
        if (Environment.GetEnvironmentVariable("FEEDING_SHOTS") is { Length: > 0 } folder) await Page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
        // As a string, evaluated by the browser's tools: works with the page's own scripts off.
        var wrong = await Page.EvaluateAsync<string[]>("""
            () => {
              const main = document.getElementById('main'), out = [];
              if (main.scrollWidth > main.clientWidth) out.push(`main is ${main.scrollWidth} wide in ${main.clientWidth}`);
              // On a phone with several children the page is in a strip of its own.
              const pane = main.querySelector('.fd-pane');
              if (pane && pane.scrollWidth > pane.clientWidth) out.push(`the page is ${pane.scrollWidth} wide in ${pane.clientWidth}`);
              for (const e of main.querySelectorAll('a.btn, button, summary, .seg label, .pick, .quick a')) {
                const r = e.getBoundingClientRect();
                if (r.width && (r.height < 44 || r.right > innerWidth + 1)) out.push(`${e.outerHTML.slice(0, 80)}: ${r.width}x${r.height}`);
              }
              // A figure cut short is another figure: 24 hours read as 2.
              for (const e of document.querySelectorAll('input:is([inputmode=numeric], [inputmode=decimal], [data-step])')) {
                const s = getComputedStyle(e), room = e.clientWidth - parseFloat(s.paddingLeft) - parseFloat(s.paddingRight), pen = document.createElement('canvas').getContext('2d');
                pen.font = `${s.fontWeight} ${s.fontSize} ${s.fontFamily}`;
                // At least three figures, whatever is in it now.
                const need = Math.max(pen.measureText(e.value).width, pen.measureText('000').width);
                if (e.clientWidth && room < need) out.push(`${e.name}: room for ${room} of ${need}`);
              }
              // An iPhone draws these at a size of its own, over what's beside them, unless told not to. No browser here does, so it's the telling that's looked for.
              for (const e of document.querySelectorAll('input:is([type=date], [type=time], [type=month])')) {
                const s = getComputedStyle(e), r = e.getBoundingClientRect(), p = e.parentElement.getBoundingClientRect();
                if (s.appearance !== 'none' || s.minWidth !== '0px' || (r.width && r.right > p.right + 1)) out.push(`${e.outerHTML.slice(0, 80)}: ${s.appearance}, ${s.minWidth}, ${r.right} of ${p.right}`);
              }
              return out;
            }
            """);
        Assert.Empty(wrong);
    }

    public async ValueTask DisposeAsync()
    {
        await TracesAttribute.BeforeClosingAsync(Page.Context);
        await Page.Context.DisposeAsync();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
