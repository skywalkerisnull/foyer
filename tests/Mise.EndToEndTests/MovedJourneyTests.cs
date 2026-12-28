using System.Net;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Foyer.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Mise.EndToEndTests;

/// <summary>
/// Mise's old address after the move (deploy/mise/moved), for a phone that had Mise installed: with Mise's own service worker and offline
/// script as they were, and the real container and Foyer on the other side. The way back to an old saved plan has to be gone.
/// </summary>
[Collection(E2eCollection.Name)]
public sealed class MovedJourneyTests(E2eFixture fixture) : IAsyncLifetime
{
    private OldAddress old = null!;

    public async ValueTask InitializeAsync() => old = await OldAddress.StartAsync(fixture.BaseUrl);
    public ValueTask DisposeAsync() => old.DisposeAsync();

    [Fact]
    public async Task An_installed_app_shows_what_was_waiting_then_goes_to_Foyer_and_never_back_to_the_old_plan()
    {
        var page = await InstalledAsync();
        await OpenSavedPlanAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 change to send");
        await page.GotoAsync($"{old.Url}/shopping/{OldAddress.Week}");
        await page.GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(page.Locator("#offline-bar")).ToContainTextAsync("1 tick");

        old.Now = Answering.Moved;
        await page.GotoAsync(old.Url + "/plan");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Mise has moved to Foyer");
        await Expect(page.Locator("#changes li")).ToHaveCountAsync(2);
        await Expect(page.Locator("#changes")).ToContainTextAsync("Remove Old lasagne");
        await Expect(page.Locator("#changes")).ToContainTextAsync("Already have, or bought: butter");
        await Expect(page.Locator("body")).Not.ToContainTextAsync("Old plan");
        await NothingIsLeftAsync(page);

        // It's still there the next time, until they say so.
        await page.ReloadAsync();
        await Expect(page.Locator("#changes li")).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Button, new() { Name = "I've done these" }).ClickAsync();
        await page.WaitForURLAsync(fixture.BaseUrl + "/mise/plan");
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();

        await page.GotoAsync(old.Url + "/");
        await page.WaitForURLAsync(fixture.BaseUrl + "/mise/plan");

        // And with no connection at all, there's no plan from before to be taken for today's.
        old.Now = Answering.Away;
        await page.GotoAsync(old.Url + "/plan");
        await Expect(page.Locator("body")).ToHaveTextAsync("Forbidden");
    }

    [Fact]
    public async Task With_nothing_waiting_it_goes_straight_to_the_same_page_in_Foyer()
    {
        var page = await InstalledAsync();
        old.Now = Answering.Moved;
        await page.GotoAsync($"{old.Url}/shopping/{OldAddress.Week}?view=meals");
        await page.WaitForURLAsync($"{fixture.BaseUrl}/mise/shopping/{OldAddress.Week}?view=meals");
        await page.GotoAsync(old.Url + "/products/shared?title=&text=&url=https%3A%2F%2Fwww.coles.com.au%2Fproduct%2Fbutter-250g-1234567");
        await page.WaitForURLAsync(url => url.StartsWith(fixture.BaseUrl + "/mise/products/new", StringComparison.Ordinal) && url.Contains("butter-250g-1234567", StringComparison.Ordinal));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_page_left_open_from_before_finds_out_by_itself(bool saved)
    {
        var page = await InstalledAsync();
        if (saved)
        {
            await OpenSavedPlanAsync(page);
            await page.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
            await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 change to send");
        }

        old.Now = Answering.Moved;
        // As when the app is opened again after being out of sight; otherwise it looks every 15 seconds.
        await page.EvaluateAsync("document.dispatchEvent(new Event('visibilitychange'))");
        if (saved) await Expect(page.Locator("#changes")).ToContainTextAsync("Remove Old lasagne", new() { Timeout = 20_000 });
        else await page.WaitForURLAsync(url => url.StartsWith(fixture.BaseUrl + "/mise/plan", StringComparison.Ordinal), new() { Timeout = 20_000 });
        if (saved) await NothingIsLeftAsync(page);
    }

    /// <summary>The page was open from before and has heard of nothing yet. Mise's own htmx sends what's pressed, and its script keeps what isn't answered.</summary>
    [Fact]
    public async Task What_is_pressed_on_a_page_left_open_is_kept_and_shown()
    {
        var page = await InstalledAsync();
        await page.GotoAsync($"{old.Url}/shopping/{OldAddress.Week}");
        await page.WaitForFunctionAsync("() => window.htmx && !document.documentElement.dataset.saved");
        old.Now = Answering.Moved;
        await page.GetByRole(AriaRole.Checkbox).ClickAsync();
        await Expect(page.Locator("#changes")).ToContainTextAsync("Already have, or bought: butter", new() { Timeout = 30_000 });
    }

    [Fact]
    public async Task Everything_that_can_wait_is_said_in_words()
    {
        var page = await InstalledAsync();
        old.Now = Answering.Moved;
        // A page of that address with no script of its own, to put things in its storage.
        await page.GotoAsync(old.Url + "/health/live");
        await page.EvaluateAsync("""
            () => {
              const id = '0197c9d4-0000-7000-8000-000000000001', c = (url, label, ...fields) => ({ id, url, label, fields, user: 'x' });
              localStorage.setItem('mise-ticks', JSON.stringify({ a: { week: '2026-12-26', key: 'flour#coles:123', checked: false, at: 1 }, b: { week: '2026-12-26', key: 'eggs', checked: false, at: 2 } }));
              localStorage.setItem('mise-cooks', JSON.stringify({ s: null, ['session-' + id]: { id: 'session-' + id, title: 'Roast lamb' }, p: { id: 'phone-' + Date.now().toString(36), title: 'Minestrone', done: { 1: 1 } } }));
              localStorage.setItem('mise-problems', JSON.stringify([{ label: 'Vote: Soup', why: "It's no longer there." }]));
              localStorage.setItem('mise-outbox', JSON.stringify([
                c('/plan/2026-12-26/entries', '<b>Fish pie</b>', ['date', '2026-12-29'], ['slot', '3'], ['meal', 'r:' + id], ['with', ''], ['mode', 'plan']),
                c('/plan/entries/' + id + '/roast', 'Roast lamb: meat weight', ['date', '2026-12-30'], ['kg', '2.1'], ['doneness', 'MediumRare']),
                c('/plan/entries/' + id + '/picks', 'Tacos: picks', ['date', '2026-12-30'], ['pick', 'corn'], ['pick', 'avocado']),
                c('/freezer', 'Freeze Ragu', ['recipeId', id], ['containers', '2'], ['portions', '3'], ['frozenOn', '2026-12-28'], ['part', 'the sauce']),
                c('/pantry', 'Add peas', ['name', 'peas'], ['location', '4'], ['note', 'half a bag']),
                c('/cook/sessions/' + id + '/steps/3/complete', 'Step 3'),
                c('/something/new', 'Else', ['colour', 'blue']),
              ]));
            }
            """);
        await page.GotoAsync(old.Url + "/plan");
        var said = await page.Locator("#changes li").AllInnerTextsAsync();
        Assert.Equal(
        [
            "Need to buy: flour, eggs\nShopping list for the week of Saturday 26 December",
            "Add to the plan: <b>Fish pie</b>\nTuesday 29 December · dinner",
            "Roast lamb: meat weight\nWednesday 30 December · Weighs 2.1 kg · Cooked medium rare",
            "Tacos: picks\nWednesday 30 December · Picked: corn, avocado",
            "Freeze Ragu\nContainers: 2 · Portions: 3 · Frozen on Monday 28 December · Only the sauce",
            "Add peas\nName: peas · In the freezer · Note: half a bag",
            "Step 3\nRoast lamb",
            "Else\ncolour: blue",
            "Vote: Soup\nMise couldn't save this. It's no longer there.",
            "You were cooking Minestrone\nStart it again in Foyer: 1 step was done.",
        ], said.Select(s => s.Replace(",\u00a0", " ", StringComparison.Ordinal).Replace("day, ", "day ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task It_serves_nothing_private_and_takes_nothing()
    {
        old.Now = Answering.Moved;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(old.Url) };
        async Task GoesAsync(string from, string to)
        {
            using var answer = await http.GetAsync("/go" + from, TestContext.Current.CancellationToken);
            Assert.Equal((HttpStatusCode.Redirect, fixture.BaseUrl + to), (answer.StatusCode, answer.Headers.Location?.OriginalString));
        }

        await GoesAsync("/", "/mise/plan");
        await GoesAsync("/plan", "/mise/plan");
        await GoesAsync("/plan/2026-12-26?earlier=1", "/mise/plan/2026-12-26?earlier=1");
        await GoesAsync("/recipes/0197c9d4-0000-7000-8000-000000000001?a=b%20c&d=%0d%0aX:1", "/mise/recipes/0197c9d4-0000-7000-8000-000000000001?a=b%20c&d=%0d%0aX:1");
        await GoesAsync("/more", "/mise/more");
        await GoesAsync("/settings", "/mise/more");
        await GoesAsync("/notifications", "/notifications");
        // Anything else to the plan, and what was in its address stays behind: a sign-in's code, say.
        await GoesAsync("/signin-oidc?code=secret", "/mise/plan");
        await GoesAsync("//evil.example/plan", "/mise/plan");
        await GoesAsync("/planet", "/mise/plan");

        foreach (var (method, path) in new[] { ("GET", "/v1/recipes"), ("GET", "/mcp"), ("GET", "/.well-known/oauth-protected-resource/mcp"), ("POST", "/mcp"), ("POST", "/plan/entries/x/vote"), ("PUT", "/v1/recipes/x"), ("DELETE", "/v1/recipes/x"), ("POST", "/go/plan") })
        {
            using var asked = new HttpRequestMessage(new HttpMethod(method), path);
            if (method != "GET") asked.Content = new StringContent(new string('x', 3_000_000));
            using var answer = await http.SendAsync(asked, TestContext.Current.CancellationToken);
            Assert.Equal((path, HttpStatusCode.Gone), (path, answer.StatusCode));
        }

        foreach (var path in new[] { "/", "/plan", "/go/plan", "/sw.js", "/js/moved.js", "/css/moved.css", "/js/pwa.js", "/v1/recipes", "/health/live" })
        {
            using var answer = await http.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.False(answer.Headers.Contains("Set-Cookie"), path);
            var policy = Assert.Single(answer.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("default-src 'none'; script-src 'self';", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
            Assert.Equal(["nosniff"], answer.Headers.GetValues("X-Content-Type-Options"));
            Assert.Equal(["no-referrer"], answer.Headers.GetValues("Referrer-Policy"));
            // Missing: Mise's script then uses the copy it has.
            Assert.Equal(path != "/js/pwa.js", answer.Headers.Contains("X-Mise"));
        }

        using var worker = await http.GetAsync("/sw.js", TestContext.Current.CancellationToken);
        Assert.Equal("text/javascript", worker.Content.Headers.ContentType?.MediaType);
        // Something pressed on a page still open is kept by Mise's script only when it thinks nobody answered; a piece of a page loads the whole of it.
        using var pressed = new HttpRequestMessage(HttpMethod.Post, "/plan/entries/x/vote") { Headers = { { "HX-Request", "true" } } };
        using var refused = await http.SendAsync(pressed, TestContext.Current.CancellationToken);
        Assert.False(refused.Headers.Contains("X-Mise"));
        Assert.False(refused.Headers.Contains("HX-Refresh"));
        using var piece = new HttpRequestMessage(HttpMethod.Get, "/plan/_add") { Headers = { { "HX-Request", "true" } } };
        using var whole = await http.SendAsync(piece, TestContext.Current.CancellationToken);
        Assert.Equal(["true"], whole.Headers.GetValues("HX-Refresh"));

        Assert.Equal("", await old.WrittenDownAsync());
    }

    /// <summary>Signed in to Foyer, and at the old address with today's Mise's own worker in charge and this week's pages saved: every one of these is checked.</summary>
    private async Task<IPage> InstalledAsync()
    {
        var page = await fixture.SignInAsync("alex", width: 390, height: 844, serviceWorker: true);
        await page.GotoAsync(old.Url + "/plan");
        await page.UntilAsync($$"""
            async () => navigator.serviceWorker.controller?.state === 'activated' && !!await caches.match('/plan/{{OldAddress.Week}}') && !!await caches.match('/shopping/{{OldAddress.Week}}') && !!await caches.match('/offline/data')
            """);
        Assert.Equal([old.Url + "/sw.js", OldAddress.Shell, "Old plan", "Old shopping"], await page.EvaluateAsync<string[]>($$"""
            async () => {
              const saved = async path => new DOMParser().parseFromString(await (await (await caches.open('mise-pages-v1')).match(path)).text(), 'text/html').querySelector('h1').textContent;
              return [navigator.serviceWorker.controller.scriptURL, (await caches.keys()).find(k => k.startsWith('mise-shell-')), await saved('/plan/{{OldAddress.Week}}'), await saved('/shopping/{{OldAddress.Week}}')];
            }
            """));
        return page;
    }

    /// <summary>With no connection, the plan the worker saved comes up. Nothing else could answer: the address itself says "Forbidden".</summary>
    private async Task OpenSavedPlanAsync(IPage page)
    {
        old.Now = Answering.Away;
        await page.GotoAsync(old.Url + "/plan");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-saved", new System.Text.RegularExpressions.Regex("."));
        await Expect(page.Locator("h1")).ToHaveTextAsync("Old plan");
    }

    private static Task NothingIsLeftAsync(IPage page) => page.UntilAsync(
        "async () => (await navigator.serviceWorker.getRegistrations()).length === 0 && !(await caches.keys()).some(k => k.startsWith('mise-shell'))");
}

public enum Answering { Mise, Away, Moved }

/// <summary>One address that is Mise as it was, then out of reach or what has taken its place: a browser can't tell them apart but by what they answer.</summary>
internal sealed class OldAddress : IAsyncDisposable
{
    /// <summary>The Saturday this week began, by the clock the browser has.</summary>
    public static string Week { get; } = PlanUi.WeekOf(PlanUi.Today());

    private const string Build = "aaaaaaaaaaaa";
    /// <summary>What Mise's worker, and only this build of it, calls the files it keeps.</summary>
    public const string Shell = "mise-shell-" + Build;
    private static readonly string Files = AppContext.BaseDirectory;
    private readonly HttpClient toMoved = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly string conf = Path.Combine(Path.GetTempPath(), $"mise-moved-{Guid.NewGuid():N}.conf");
    private WebApplication app = null!;
    private IContainer moved = null!;

    public string Url { get; private set; } = "";
    public Answering Now { get; set; } = Answering.Mise;

    public static async Task<OldAddress> StartAsync(string foyer)
    {
        var it = new OldAddress();
        var settings = await File.ReadAllTextAsync(Path.Combine(Files, "moved", "nginx.conf"));
        Assert.Contains("https://foyer.home.example", settings, StringComparison.Ordinal);
        await File.WriteAllTextAsync(it.conf, settings.Replace("https://foyer.home.example", foyer, StringComparison.Ordinal));
        // As deploy/mise/moved/docker-compose.yml runs it.
        it.moved = new ContainerBuilder("nginx:1.29-alpine")
            .WithBindMount(it.conf, "/etc/nginx/nginx.conf", DotNet.Testcontainers.Configurations.AccessMode.ReadOnly)
            .WithBindMount(Path.Combine(Files, "moved", "site"), "/site", DotNet.Testcontainers.Configurations.AccessMode.ReadOnly)
            .WithTmpfsMount("/tmp")
            .WithCreateParameterModifier(p => (p.User, p.HostConfig!.ReadonlyRootfs, p.HostConfig.CapDrop) = ("101:101", true, ["ALL"]))
            .WithPortBinding(8080, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/health/live").ForPort(8080)))
            .Build();
        await it.moved.StartAsync();
        it.toMoved.BaseAddress = new Uri($"http://localhost:{it.moved.GetMappedPublicPort(8080)}");

        it.Url = $"http://localhost:{Foyer.Tests.Ports.Free()}";
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(it.Url);
        builder.Logging.ClearProviders();
        it.app = builder.Build();
        it.app.Run(it.AnswerAsync);
        await it.app.StartAsync();
        return it;
    }

    /// <summary>What the container has said since it was ready: nothing, or an address could be in it.</summary>
    public async Task<string> WrittenDownAsync()
    {
        var (said, errors) = await moved.GetLogsAsync();
        return string.Concat((said + errors).Split('\n').Where(l => l.Contains("GET ", StringComparison.Ordinal) || l.Contains("POST ", StringComparison.Ordinal) || l.Contains("secret", StringComparison.Ordinal)));
    }

    private Task AnswerAsync(HttpContext http) => Now switch
    {
        Answering.Mise => MiseAsync(http),
        Answering.Moved => MovedAsync(http),
        _ => PlainAsync(http, 403, "text/plain", "Forbidden"),
    };

    private async Task MovedAsync(HttpContext http)
    {
        using var asked = new HttpRequestMessage(new HttpMethod(http.Request.Method), http.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget is var target && target.StartsWith("//", StringComparison.Ordinal) ? toMoved.BaseAddress + target[1..] : target);
        if (http.Request.Headers["HX-Request"] is { Count: > 0 } hx) asked.Headers.Add("HX-Request", (string?)hx);
        if (http.Request.ContentLength is > 0) asked.Content = new StreamContent(http.Request.Body);
        using var answer = await toMoved.SendAsync(asked);
        http.Response.StatusCode = (int)answer.StatusCode;
        foreach (var (name, values) in answer.Headers.Concat(answer.Content.Headers))
            if (name is not ("Transfer-Encoding" or "Connection" or "Keep-Alive")) http.Response.Headers[name] = values.ToArray();
        await answer.Content.CopyToAsync(http.Response.Body);
    }

    /// <summary>As much of Mise as its worker and offline script need: the pages they save, with one thing to press on each.</summary>
    private static async Task MiseAsync(HttpContext http)
    {
        http.Response.Headers["X-Mise"] = Build;
        var path = http.Request.Path.Value!;
        if (path == "/sw.js") await PlainAsync(http, 200, "text/javascript", (await File.ReadAllTextAsync(Path.Combine(Files, "mise-as-it-was", "sw.js"))).Replace("__MISE_VERSION__", Build, StringComparison.Ordinal));
        else if (path == "/js/pwa.js") await PlainAsync(http, 200, "text/javascript", await File.ReadAllTextAsync(Path.Combine(Files, "mise-as-it-was", "pwa.js")));
        else if (path == "/js/htmx.min.js") await PlainAsync(http, 200, "text/javascript", await File.ReadAllTextAsync(Path.Combine(Files, "mise-as-it-was", "htmx.min.js")));
        else if (path == "/offline/data") await PlainAsync(http, 200, "application/json", """{"saves":[]}""");
        else if (path.StartsWith("/plan", StringComparison.Ordinal)) await PageAsync(http, """
            <h1>Old plan</h1><div class="entry"><h3>Old lasagne</h3><form method="post" action="/plan/entries/0197c9d4-0000-7000-8000-000000000002/delete"><button>Remove</button></form></div>
            """);
        else if (path.StartsWith("/shopping", StringComparison.Ordinal)) await PageAsync(http, $"""
            <h1>Old shopping</h1><div id="shopping-list"><ul><li data-item-key="butter"><form method="post" action="/shopping/{Week}/check" hx-post="/shopping/{Week}/check" hx-target="#shopping-list" hx-swap="outerHTML"><input type="hidden" name="key" value="butter"><input type="hidden" name="checked" value="true">
            <button role="checkbox" aria-checked="false" aria-label="Already have butter"><span class="check"></span><span class="row__title">butter</span></button></form></li></ul></div>
            """);
        else await PlainAsync(http, 200, path.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/plain", "");
    }

    private static Task PageAsync(HttpContext http, string main) => PlainAsync(http, 200, "text/html; charset=utf-8", $"""
        <!DOCTYPE html><html lang="en-AU"><head><title>Mise</title><meta name="mise-user" content="alex"><meta name="mise-version" content="{Build}"><script src="/js/htmx.min.js" defer></script><script src="/js/pwa.js" defer></script></head>
        <body><div id="app"><p id="offline-bar" class="offline-bar" role="status" hidden></p><main>{main}</main></div></body></html>
        """);

    private static Task PlainAsync(HttpContext http, int status, string type, string body)
    {
        (http.Response.StatusCode, http.Response.ContentType, http.Response.Headers.CacheControl) = (status, type, "no-store");
        return http.Response.WriteAsync(body);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        await moved.DisposeAsync();
        toMoved.Dispose();
        File.Delete(conf);
    }
}
