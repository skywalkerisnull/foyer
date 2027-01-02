using Feeding.Module.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>The camera filling the screen, and what it says of a picture that stops. The picture is drawn by the page, as there's no camera to send one, but played as any other. Pictures where FEEDING_SHOTS says.</summary>
public class CameraFullJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private const string Room = """
        window.asked = 0; window.locks = []; window.freeze = false; window.refuse = null;
        window.RTCPeerConnection = class {
          iceGatheringState = 'complete'; localDescription = { sdp: 'v=0 offer' };
          addTransceiver() { } addEventListener() { } close() { } async createOffer() { return {}; } async setLocalDescription() { }
          async setRemoteDescription() {
            window.asked++;
            const c = Object.assign(document.createElement('canvas'), { width: 1280, height: 720 }), pen = c.getContext('2d');
            let n = 0;
            const draw = () => {
              if (window.freeze) return;
              pen.fillStyle = '#39424a'; pen.fillRect(0, 0, 1280, 720);
              pen.fillStyle = '#77838c'; pen.fillRect(300, 330, 680, 300); pen.fillStyle = '#b9c2c8'; pen.fillRect(340, 290, 600, 90);
              pen.fillStyle = '#fff'; pen.font = '40px monospace'; pen.fillText('02-01-2031 03:10:' + String(Math.floor(n / 20) % 60).padStart(2, '0'), 30, 60);
              pen.fillRect(n++ * 8 % 1280, 700, 60, 8);
            };
            draw(); setInterval(draw, 50);
            this.ontrack({ streams: [c.captureStream(20)] });
          }
        };
        const play = HTMLMediaElement.prototype.play;
        HTMLMediaElement.prototype.play = function () { return window.refuse?.(this) ? Promise.reject(new DOMException('no', 'NotAllowedError')) : play.call(this); };
        const lock = { request: async () => { const l = new EventTarget(); l.on = true; l.release = async () => { l.on = false; l.dispatchEvent(new Event('release')); }; window.locks.push(l); return l; } };
        Object.defineProperty(Navigator.prototype, 'wakeLock', { get: () => lock, configurable: true });
        """;
    // An iPhone has no full screen for a page to ask for.
    private const string Phone = "delete Element.prototype.requestFullscreen; delete Element.prototype.webkitRequestFullscreen;";

    private static readonly string AsItWas = "() => window.was === document.querySelector('video') && window.stream === document.querySelector('video').srcObject && window.asked === 1";

    private static ILocator Said(IPage page) => page.Locator("[data-said]");
    private static ILocator Box(IPage page) => page.Locator("[data-box]");

    private async Task InAsync(int width, int height, bool dark, bool phone, Func<IPage, Visit, FeedingApp, Task> then, IBrowser? browser = null)
    {
        await using var gateway = await CameraGateway.StartAsync();
        await using var app = await FeedingApp.StartAsync(Containers, null, "--Camera:Gateway=" + gateway.Address);
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        visit.Failing = "/feeding/camera";
        var page = visit.Page;
        if (browser is not null)
        {
            // Signed in as they are: WebKit keeps no secure cookie for an address that isn't.
            var context = await browser.NewContextAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
            await context.AddCookiesAsync((await page.Context.CookiesAsync()).Where(c => app.Address.Host.EndsWith(c.Domain.TrimStart('.'), StringComparison.Ordinal))
                .Select(c => new Cookie { Name = Foyer.Tests.PlainCookies.Name(c.Name), Value = c.Value, Domain = c.Domain, Path = c.Path, HttpOnly = c.HttpOnly, Secure = false, SameSite = SameSiteAttribute.Lax }));
            page = await context.NewPageAsync();
        }

        await page.SetViewportSizeAsync(width, height);
        await page.AddInitScriptAsync(Room + (phone ? Phone : ""));
        await page.GotoAsync(app.Address + "feeding/charts");
        await page.GotoAsync(app.Address + "feeding/camera");
        await Expect(Said(page)).ToHaveTextAsync(Live);
        await page.EvaluateAsync("() => { window.was = document.querySelector('video'); window.stream = window.was.srcObject; }");
        await then(page, visit, app);
    }

    private static readonly System.Text.RegularExpressions.Regex Live = new("^Live");

    private static async Task FillsAsync(IPage page, int width, int height, bool turned)
    {
        await Expect(page.Locator("[data-leave]")).ToBeVisibleAsync();
        // The screen's own full screen takes a moment.
        await page.WaitForFunctionAsync("([w, h]) => { const r = document.querySelector('video').getBoundingClientRect(); return Math.abs(r.width - w) < 1 && Math.abs(r.height - h) < 1 && Math.abs(r.x) < 1 && Math.abs(r.y) < 1; }", new[] { width, height });
        // On its side, its own width goes down the screen.
        Assert.Equal(turned ? height : width, await page.EvaluateAsync<int>("() => document.querySelector('video').offsetWidth"));
        // Nothing of the page is over it, in any corner.
        await page.WaitForFunctionAsync("() => [[3, 3], [innerWidth - 3, 3], [3, innerHeight - 3], [innerWidth - 3, innerHeight - 3], [innerWidth / 2, innerHeight / 2]].every(([x, y]) => document.querySelector('[data-box]').contains(document.elementFromPoint(x, y)))");
        foreach (var button in await page.Locator("[data-box] button:visible").AllAsync())
        {
            var at = (await button.BoundingBoxAsync())!;
            Assert.True(at.X >= 0 && at.Y >= 0 && at.X + at.Width <= width && at.Y + at.Height <= height && at.Width >= 44 && at.Height >= 44, $"{await button.InnerTextAsync()}: {at.X},{at.Y} {at.Width}x{at.Height}");
        }
    }

    [Theory, InlineData(390, 844, true, true), InlineData(390, 844, false, true), InlineData(844, 390, true, true), InlineData(320, 568, true, true), InlineData(1440, 900, true, false), InlineData(1440, 900, false, false)]
    public Task It_fills_the_screen_and_goes_on_playing(int width, int height, bool dark, bool phone) => InAsync(width, height, dark, phone, async (page, visit, _) =>
    {
        var look = $"{width}-{(dark ? "dark" : "light")}";
        Assert.False(await page.Locator("video").EvaluateAsync<bool>("v => v.controls"));
        await visit.LooksRightAsync("camera-live-" + look);
        var button = (await page.Locator("[data-full]").BoundingBoxAsync())!;
        var picture = (await page.Locator("video").BoundingBoxAsync())!;
        Assert.True(button.Width >= 44 && button.Height >= 44 && picture.X + picture.Width - button.X - button.Width < 12 && button.Y - picture.Y < 12);
        var steps = await page.EvaluateAsync<int>("() => history.length");

        await page.GetByRole(AriaRole.Button, new() { Name = "Full screen" }).ClickAsync();
        await FillsAsync(page, width, height, turned: height > width);
        Assert.Equal(!phone, await page.EvaluateAsync<bool>("() => document.fullscreenElement !== null"));
        await Expect(Said(page)).ToHaveTextAsync(Live);
        await Expect(Said(page)).ToBeInViewportAsync();
        Assert.Equal(1, await page.EvaluateAsync<int>("() => window.locks.filter(l => l.on).length"));
        await page.ScreenshotAsync(Shot("camera-full-" + look));
        if (phone)
        {
            // The phone itself is turned, and back.
            await page.SetViewportSizeAsync(height, width);
            await FillsAsync(page, height, width, turned: width > height);
            await page.ScreenshotAsync(Shot("camera-full-turned-" + look));
            await page.SetViewportSizeAsync(width, height);
            await FillsAsync(page, width, height, turned: height > width);
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(Box(page)).Not.ToHaveAttributeAsync("data-full", "");
        await Expect(page.Locator("h1")).ToBeInViewportAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("() => window.locks.filter(l => l.on).length"));

        // Pressed twice, in and out.
        await page.Locator("video").DblClickAsync();
        await FillsAsync(page, width, height, turned: height > width);
        await page.Locator("video").DblClickAsync(new() { Position = new() { X = 200, Y = 150 } });
        await Expect(Box(page)).Not.ToHaveAttributeAsync("data-full", "");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(steps + 1, await page.EvaluateAsync<int>("() => history.length"));
        Assert.True(await page.EvaluateAsync<bool>(AsItWas), "The picture was started again.");
        Assert.EndsWith("/feeding/camera", page.Url, StringComparison.Ordinal);
    });

    [Fact]
    public Task Escape_and_a_phones_back_leave_it_and_then_back_leaves_the_page() => InAsync(390, 844, true, true, async (page, _, app) =>
    {
        foreach (var way in (string[])["Escape", "back"])
        {
            await page.Locator("[data-full]").ClickAsync();
            await FillsAsync(page, 390, 844, true);
            await Expect(page.Locator("[data-leave]")).ToBeFocusedAsync();
            for (var tabs = 0; tabs < 6; tabs++) await page.Keyboard.PressAsync("Tab");
            Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('[data-box]').contains(document.activeElement)"));
            if (way == "back") await page.EvaluateAsync("() => history.back()"); else await page.Keyboard.PressAsync(way);
            await Expect(Box(page)).Not.ToHaveAttributeAsync("data-full", "");
            await Expect(page.Locator("button[data-full]")).ToBeFocusedAsync();
            await page.WaitForTimeoutAsync(300);
            Assert.True(await page.EvaluateAsync<bool>(AsItWas), way);
            Assert.Equal(0, await page.EvaluateAsync<int>("() => window.locks.filter(l => l.on).length"));
        }

        // The page opened again under them, as when they've had to sign in again: still full.
        await page.Locator("[data-full]").ClickAsync();
        await FillsAsync(page, 390, 844, true);
        await page.ReloadAsync();
        await FillsAsync(page, 390, 844, true);
        await Expect(Said(page)).ToHaveTextAsync(Live);
        await page.Keyboard.PressAsync("Escape");
        await Expect(Box(page)).Not.ToHaveAttributeAsync("data-full", "");
        await page.WaitForTimeoutAsync(300);
        await page.GoBackAsync();
        await Expect(page).ToHaveURLAsync(app.Address + "feeding/charts");
    });

    [Theory, InlineData(390, 844), InlineData(1440, 900)]
    public Task A_picture_that_sticks_never_looks_live(int width, int height) => InAsync(width, height, true, width == 390, async (page, _, _) =>
    {
        await page.Locator("[data-full]").ClickAsync();
        await FillsAsync(page, width, height, height > width);
        await Expect(page.Locator("video")).ToHaveCSSAsync("filter", "none");
        // Its clock goes on, as some browsers' does, and so may its sound. Only the pictures have stopped.
        await page.EvaluateAsync("""
            () => { const began = Date.now(); Object.defineProperty(HTMLMediaElement.prototype, 'currentTime', { get: () => (Date.now() - began) / 1000 }); window.freeze = true; }
            """);
        await Expect(Said(page)).ToHaveTextAsync("Lost the picture. Trying again.");
        await Expect(page.Locator("video")).Not.ToHaveCSSAsync("filter", "none");
        var said = (await Said(page).BoundingBoxAsync())!;
        // In the middle, and large.
        Assert.InRange(said.X + said.Width / 2, width / 2 - 2, width / 2 + 2);
        Assert.InRange(said.Y + said.Height / 2, height / 2 - 2, height / 2 + 2);
        Assert.Equal("28px", await Said(page).EvaluateAsync<string>("p => getComputedStyle(p).fontSize"));
        await page.ScreenshotAsync(Shot($"camera-lost-{width}"));
        // Asked for again, and live in its own time.
        await page.EvaluateAsync("() => { window.freeze = false; }");
        await Expect(Said(page)).ToHaveTextAsync(Live, new() { Timeout = 15_000 });
        await Expect(page.Locator("video")).ToHaveCSSAsync("filter", "none");
        await FillsAsync(page, width, height, height > width);
    });

    [Fact]
    public Task Stopped_by_the_phone_it_starts_again_and_paused_by_them_it_doesnt() => InAsync(390, 844, true, true, async (page, visit, _) =>
    {
        // As an iPhone does by itself.
        await page.EvaluateAsync("() => document.querySelector('video').pause()");
        await page.WaitForFunctionAsync("() => !document.querySelector('video').paused");
        await Expect(Said(page)).ToHaveTextAsync(Live);

        // Away to another app and back. What's shown first then is what was there as they left, and it mustn't say Live.
        await page.EvaluateAsync("() => { window.away = true; Object.defineProperty(Document.prototype, 'hidden', { get: () => window.away, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); document.querySelector('video').pause(); }");
        await Expect(Said(page)).Not.ToHaveTextAsync(Live);
        await page.WaitForTimeoutAsync(1500);
        await Expect(Said(page)).Not.ToHaveTextAsync(Live);
        await page.EvaluateAsync("() => { window.away = false; document.dispatchEvent(new Event('visibilitychange')); }");
        await Expect(Said(page)).ToHaveTextAsync(Live);
        Assert.False(await page.Locator("video").EvaluateAsync<bool>("v => v.paused"));

        await page.GetByRole(AriaRole.Button, new() { Name = "Pause" }).ClickAsync();
        await Expect(Said(page)).ToHaveTextAsync("Paused");
        await page.EvaluateAsync("() => document.dispatchEvent(new Event('visibilitychange'))");
        await page.WaitForTimeoutAsync(1500);
        await Expect(Said(page)).ToHaveTextAsync("Paused");
        Assert.True(await page.Locator("video").EvaluateAsync<bool>("v => v.paused"));
        await visit.LooksRightAsync("camera-paused");
        await page.GetByRole(AriaRole.Button, new() { Name = "Start the picture" }).ClickAsync();
        await Expect(Said(page)).ToHaveTextAsync(Live);

        // The sound stays as they chose when the phone has stopped it.
        var sound = page.Locator("[data-sound]");
        if (await sound.InnerTextAsync() == "Turn the sound on") await sound.ClickAsync();
        await sound.ClickAsync();
        await Expect(Said(page)).ToHaveTextAsync("Live, with no sound");
        await page.EvaluateAsync("() => document.querySelector('video').pause()");
        await page.WaitForFunctionAsync("() => !document.querySelector('video').paused");
        await Expect(Said(page)).ToHaveTextAsync("Live, with no sound");
        Assert.True(await page.EvaluateAsync<bool>(AsItWas));
    });

    [Fact]
    public Task Where_the_phone_wants_a_tap_it_says_so_in_full_screen_too() => InAsync(390, 844, true, true, async (page, _, _) =>
    {
        await page.Locator("[data-full]").ClickAsync();
        await page.EvaluateAsync("() => { window.refuse = () => true; document.querySelector('video').pause(); }");
        await Expect(Said(page)).ToHaveTextAsync("Press “Start the picture” to see it.");
        await FillsAsync(page, 390, 844, true);
        await page.EvaluateAsync("() => document.addEventListener('click', () => { window.refuse = null; }, true)");
        await page.Locator("[data-go]").ClickAsync();
        await Expect(Said(page)).ToHaveTextAsync(Live);
        Assert.True(await page.EvaluateAsync<bool>(AsItWas));
    });

    /// <summary>The same again where an iPhone's browser comes from. It isn't one: how a real one turns, sleeps and stops the picture can only be seen on it.</summary>
    [Fact]
    public async Task In_WebKit_too()
    {
        await using var webkit = await Browsers.WebKitAsync();
        await InAsync(390, 844, true, true, async (page, _, _) =>
        {
            await page.Locator("[data-full]").ClickAsync();
            await FillsAsync(page, 390, 844, true);
            await page.ScreenshotAsync(Shot("camera-webkit-390"));
            await page.SetViewportSizeAsync(844, 390);
            await FillsAsync(page, 844, 390, false);
            await page.SetViewportSizeAsync(390, 844);
            await page.EvaluateAsync("() => { window.freeze = true; }");
            await Expect(Said(page)).ToHaveTextAsync("Lost the picture. Trying again.");
            await page.EvaluateAsync("() => { window.freeze = false; }");
            await Expect(Said(page)).ToHaveTextAsync(Live, new() { Timeout = 15_000 });
            await page.EvaluateAsync("() => history.back()");
            await Expect(Box(page)).Not.ToHaveAttributeAsync("data-full", "");
            await Expect(Said(page)).ToHaveTextAsync(Live);
        }, webkit);
    }

    private static PageScreenshotOptions Shot(string name) => new() { Path = Environment.GetEnvironmentVariable("FEEDING_SHOTS") is { Length: > 0 } folder ? Path.Combine(folder, name + ".png") : null };
}
