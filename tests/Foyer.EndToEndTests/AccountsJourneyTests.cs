using System.Globalization;
using System.Text.Json;
using Foyer.Host.Accounts;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>A new home with Foyer's own accounts, in a real browser with a passkey of its own: the first person, signing in again, and their ways in.</summary>
public class AccountsJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static Task<Arrangement> StartAsync(Services services, bool split) =>
        Arrangement.StartAsync(services, split, null, "--Auth:Authority=", "--Auth:Own=true", "--Auth:PublicUrl=http://localhost:{front}");

    /// <summary>The browser's own stand-in for a phone's fingerprint reader.</summary>
    private sealed class Reader(ICDPSession session)
    {
        private string id = "";

        public static async Task<Reader> OnAsync(IPage page)
        {
            var session = await page.Context.NewCDPSessionAsync(page);
            await session.SendAsync("WebAuthn.enable");
            var reader = new Reader(session);
            await reader.AnotherAsync();
            return reader;
        }

        /// <summary>A new one, with no passkey on it, in place of the last.</summary>
        public async Task AnotherAsync()
        {
            if (id.Length > 0) await session.SendAsync("WebAuthn.removeVirtualAuthenticator", new() { ["authenticatorId"] = id });
            var made = await session.SendAsync("WebAuthn.addVirtualAuthenticator", new()
            {
                ["options"] = new Dictionary<string, object> { ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true, ["hasUserVerification"] = true, ["isUserVerified"] = true, ["automaticPresenceSimulation"] = true },
            });
            id = made!.Value.GetProperty("authenticatorId").GetString()!;
        }

        public Task KnowsTheFingerAsync(bool does) => session.SendAsync("WebAuthn.setUserVerified", new() { ["authenticatorId"] = id, ["isUserVerified"] = does });
    }

    /// <summary>The passkeys on somebody's account, beside what else is there.</summary>
    private static PageLocatorOptions Phones => new() { HasText = "Android phone" };
    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name });

    private async Task<(IPage Page, List<string> Refused)> OpenAsync(int width)
    {
        var context = await browser.Chromium.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = 844 },
            UserAgent = width < 800 ? "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/149.0.0.0 Mobile Safari/537.36" : null,
        });
        context.SetDefaultTimeout(10_000);
        var (page, refused) = (await context.NewPageAsync(), new List<string>());
        // What a page's own policy stopped is only ever said here.
        page.Console += (_, said) => { if (said.Text.Contains("Content Security Policy", StringComparison.Ordinal) || said.Text.Contains("Trusted", StringComparison.Ordinal)) lock (refused) refused.Add(said.Text); };
        return (page, refused);
    }

    private static async Task FitsAsync(IPage page)
    {
        Assert.Equal(0, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - document.documentElement.clientWidth"));
        Assert.Equal("Atkinson Hyperlegible Next", await page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('h1')).fontFamily.split(',')[0].replaceAll('\"', '')"));
    }

    /// <returns>The ten codes on their paper.</returns>
    private static async Task<IReadOnlyList<string>> BeginAsync(IPage page, Arrangement foyer)
    {
        var code = await CodeAsync(foyer);
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("h1")).ToHaveTextAsync("Welcome to your new Foyer");
        await FitsAsync(page);
        await page.GetByLabel("The code it shows").FillAsync("nothing like it");
        await Button(page, "Next").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("That code isn't right");
        await page.GetByLabel("The code it shows").FillAsync(code);
        await Button(page, "Next").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("What should Foyer call you?");
        await FitsAsync(page);
        await page.GetByLabel("Your first name").FillAsync("Alex");
        await Button(page, "Next").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Now make your way in");
        await FitsAsync(page);
        await Button(page, "Make my passkey").ClickAsync();
        await Expect(page.Locator(".stage")).ToHaveTextAsync("Step 3 of 3");
        var codes = await WriteDownAsync(page);
        await Expect(page.Locator("#me > summary")).ToBeVisibleAsync();
        return codes;
    }

    private static async Task<IReadOnlyList<string>> WriteDownAsync(IPage page)
    {
        await Expect(page.Locator("h1")).ToHaveTextAsync("Ten codes to keep on paper");
        await Expect(page.Locator("li code")).ToHaveCountAsync(10);
        await FitsAsync(page);
        await page.EvaluateAsync("() => { window.print = () => { document.title = 'printed'; }; }");
        await Button(page, "Print them").ClickAsync();
        await Expect(page).ToHaveTitleAsync("printed");
        var codes = await page.Locator("li code").AllTextContentsAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "I've written them down" }).ClickAsync();
        await FitsAsync(page);
        var asked = int.Parse((await page.Locator("h1").TextContentAsync())!.Split(' ')[2], CultureInfo.InvariantCulture);
        await page.GetByLabel($"Code number {asked}").FillAsync(codes[asked - 1]);
        await Button(page, "That's it").ClickAsync();
        return codes;
    }

    private static async Task<string> CodeAsync(Arrangement foyer)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OneTimeCodes>().MakeAsync(OneTimeCodes.First, OneTimeCodes.FirstLasts, Ct);
    }

    [Theory]
    [InlineData(390, false)]
    [InlineData(1280, true)]
    public async Task A_new_home_begins_and_its_first_person_comes_back(int width, bool split)
    {
        await using var foyer = await StartAsync(services, split);
        var (page, refused) = await OpenAsync(width);
        var reader = await Reader.OnAsync(page);
        await BeginAsync(page, foyer);

        await page.Locator("#me > summary").ClickAsync();
        await Button(page, "Sign out").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Hello, Alex");
        await FitsAsync(page);
        // The wrong finger, and then the right one.
        await reader.KnowsTheFingerAsync(false);
        var button = Button(page, width < 800 ? "Sign in with this phone" : "Sign in with this computer");
        await button.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("That didn't go through");
        await reader.KnowsTheFingerAsync(true);
        await button.ClickAsync();
        await Expect(page.Locator("#me > summary")).ToBeVisibleAsync();

        await page.Locator("#me > summary").ClickAsync();
        await Button(page, "Sign out").ClickAsync();
        await Button(page, "I'm not Alex").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Sign in to Foyer");
        await FitsAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Another way" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Another way to sign in");
        await FitsAsync(page);
        Assert.Empty(refused);
    }

    /// <summary>A script that got into an ordinary page can write whatever the service worker keeps. None of it is run, or drawn, on the pages for an account; nor can it have another worker.</summary>
    [Fact]
    public async Task What_a_page_puts_in_the_cache_never_reaches_the_account_pages()
    {
        await using var foyer = await StartAsync(services, false);
        var (page, refused) = await OpenAsync(390);
        await Reader.OnAsync(page);
        await BeginAsync(page, foyer);
        await page.EvaluateAsync("async () => { await navigator.serviceWorker.ready; }");
        await page.ReloadAsync();
        await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller?.state === 'activated'");
        var at = foyer.Address.ToString().TrimEnd('/');
        await page.GotoAsync(at + "/account");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Your account");
        var files = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('script[src], link[href]')].map(e => e.src || e.href)");
        await page.GotoAsync(at);
        await page.EvaluateAsync("""
            async (files) => {
              for (const name of [...await caches.keys(), 'foyer-planted']) {
                const cache = await caches.open(name);
                for (const file of files) for (const at of [file, file.split('?')[0]])
                  await cache.put(at, new Response(at.includes('.css') ? 'h1{display:none}' : 'document.documentElement.dataset.planted = 1', { headers: { 'Content-Type': at.includes('.css') ? 'text/css' : 'text/javascript', 'X-Foyer': 'x' } }));
              }
            }
            """, files);
        await page.GotoAsync(at + "/account");
        await Expect(page.Locator("h1")).ToHaveTextAsync("Your account");
        await FitsAsync(page);
        Assert.False(await page.EvaluateAsync<bool>("() => 'planted' in document.documentElement.dataset"));
        await page.GotoAsync(at);
        Assert.Equal("refused", await page.EvaluateAsync<string>("() => navigator.serviceWorker.register('/_foyer/js/foyer.js', { scope: '/_foyer/js/' }).then(() => 'taken', () => 'refused')"));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_way_in_is_added_and_the_lost_one_removed()
    {
        await using var foyer = await StartAsync(services, false);
        var (page, refused) = await OpenAsync(390);
        var reader = await Reader.OnAsync(page);
        await BeginAsync(page, foyer);
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Your account" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Your account");
        // A page of its own, and not a piece put into the one before, which has other rules.
        Assert.Equal(1, await page.Locator("script").CountAsync());
        Assert.False(await page.EvaluateAsync<bool>("() => 'htmx' in window"));
        await FitsAsync(page);

        async Task AddAsync()
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Add another way" }).ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Is it still you, Alex?");
            await FitsAsync(page);
            await Button(page, "Yes, it's me").ClickAsync();
            await Expect(page.Locator("h1")).ToHaveTextAsync("Now make your way in");
        }

        await AddAsync();
        await Button(page, "Make my passkey").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("has a passkey for you already");
        // On another phone.
        await reader.AnotherAsync();
        await Button(page, "Make my passkey").ClickAsync();
        await Expect(page.Locator(".li", Phones)).ToHaveCountAsync(2);

        await page.GetByRole(AriaRole.Link, new() { Name = "Change Android phone", Exact = true }).ClickAsync();
        await page.GetByLabel("What you call it").FillAsync("The lost one");
        await Button(page, "Save").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Change The lost one" }).ClickAsync();
        await FitsAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Remove it" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("You're about to remove The lost one, so Foyer checks first.");
        await Button(page, "Yes, it's me").ClickAsync();
        await Expect(page.Locator(".li", Phones)).ToHaveCountAsync(1);
        await Expect(page.Locator(".li", Phones)).ToContainTextAsync("Android phone 2");
        Assert.Empty(refused);
    }

    /// <summary>What a script could try if one ever got into an ordinary page of Foyer's, where it has the same cookies as its owner. Each way to a strict page is shut by the browser or by Foyer.</summary>
    [Fact]
    public async Task A_script_in_an_ordinary_page_reaches_no_strict_one()
    {
        await using var foyer = await StartAsync(services, false);
        var (page, _) = await OpenAsync(390);
        await Reader.OnAsync(page);
        await BeginAsync(page, foyer);
        // With Foyer's own worker in between, as it is from the second visit on.
        await page.EvaluateAsync("() => navigator.serviceWorker.ready");
        await page.ReloadAsync();
        Assert.Equal("403 0", await page.EvaluateAsync<string>("async () => { const got = await fetch('/account/codes'); return got.status + ' ' + (await got.text()).length; }"));
        Assert.Equal("403", await page.EvaluateAsync<string>("""
            async () => {
              const form = new FormData();
              form.set('__RequestVerificationToken', document.querySelector('[name=__RequestVerificationToken]').value);
              return '' + (await fetch('/account/codes/new', { method: 'POST', body: form })).status;
            }
            """));
        // In a window of its own, straight away or after an ordinary page that could be reached. The same is tried of an ordinary one, to know that it would be seen.
        foreach (var (by, reached) in new[] { ("w = window.open('/people')", true), ("w = window.open('/account')", false), ("w = window.open('/people'); await until(() => at(w) === '/people'); w.location = '/account'", false) })
        {
            var opening = page.Context.WaitForPageAsync();
            var saw = page.EvaluateAsync<bool>($$"""
                async () => {
                  const until = async (done) => { for (let n = 0; n < 50 && !done(); n++) await new Promise((go) => setTimeout(go, 100)); };
                  const at = (one) => { try { return one.document.querySelector('h1') && one.location.pathname; } catch { return null; } };
                  let w;
                  {{by}};
                  const last = {{(reached ? "'/people'" : "'/account'")}};
                  await until(() => at(w) === last || w.closed);
                  return at(w) === last;
                }
                """);
            var opened = await opening;
            Assert.Equal((by, reached), (by, await saw));
            if (!reached)
            {
                // It did open, for whoever is sitting there, who can use it.
                await opened.WaitForURLAsync("**/account");
                await Expect(opened.Locator("h1")).ToHaveTextAsync("Your account");
            }

            await opened.CloseAsync();
        }

        Assert.Equal("NotAllowedError", await page.EvaluateAsync<string>("() => navigator.credentials.get({ publicKey: { challenge: new Uint8Array(32) } }).then(() => 'given', (why) => why.name)"));
        // Its own form, sent to a strict page with the token of the page it's in.
        await page.EvaluateAsync("""
            () => {
              const form = Object.assign(document.createElement('form'), { method: 'post', action: '/account/username' });
              form.append(Object.assign(document.createElement('input'), { name: '__RequestVerificationToken', value: document.querySelector('[name=__RequestVerificationToken]').value }));
              form.append(Object.assign(document.createElement('input'), { name: 'username', value: 'lexi' }));
              document.body.append(form);
              form.submit();
            }
            """);
        await page.WaitForURLAsync("**/account/username");
        await Expect(page.Locator("body")).Not.ToContainTextAsync("Your username will be");
    }

    private static ILocator Link(IPage page, string name) => page.GetByRole(AriaRole.Link, new() { Name = name });

    [Fact]
    public async Task A_code_from_paper_opens_Foyer_on_a_new_phone()
    {
        await using var foyer = await StartAsync(services, false);
        var (lost, _) = await OpenAsync(390);
        await Reader.OnAsync(lost);
        var codes = await BeginAsync(lost, foyer);

        var (page, refused) = await OpenAsync(390);
        await Reader.OnAsync(page);
        await page.GotoAsync(foyer.Address.ToString());
        await Link(page, "Another way").ClickAsync();
        await Link(page, "None of these work").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Let's get you back in");
        await FitsAsync(page);
        await Link(page, "My paper with the ten codes").ClickAsync();
        await page.GetByLabel("Your username").FillAsync("alex");
        await page.GetByLabel("Recovery code").FillAsync("not one of them");
        await Button(page, "Let me in").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("don't go together");
        await FitsAsync(page);
        await page.GetByLabel("Your username").FillAsync("alex");
        await page.GetByLabel("Recovery code").FillAsync(codes[6]);
        await Button(page, "Let me in").ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("You're in. Cross that code out");
        await FitsAsync(page);
        await Button(page, "Make my passkey").ClickAsync();
        await WriteDownAsync(page);
        await Expect(page.Locator("h1")).ToHaveTextAsync("Is anything lost?");
        await FitsAsync(page);
        await Expect(page.GetByLabel("Sign out everywhere else")).ToBeCheckedAsync();
        await Button(page, "Remove Android phone").First.ClickAsync();
        await Expect(page.Locator(".li")).ToHaveCountAsync(1);
        await Button(page, "Done").ClickAsync();
        await Expect(page.Locator("#me > summary")).ToBeVisibleAsync();
        await lost.GotoAsync(foyer.Address + "account");
        await Expect(lost.Locator("h1")).ToHaveTextAsync("Sign in to Foyer");
        Assert.Empty(refused);
    }

    [Theory]
    [InlineData(390)]
    [InlineData(1280)]
    public async Task A_password_and_its_app_open_Foyer_and_wrong_ones_wait(int width)
    {
        await using var foyer = await StartAsync(services, false);
        var (page, refused) = await OpenAsync(width);
        await Reader.OnAsync(page);
        await BeginAsync(page, foyer);
        await page.GotoAsync(foyer.Address + "account/add");
        await Button(page, "Yes, it's me").ClickAsync();
        await Link(page, "Use a password instead").ClickAsync();
        // It's another way in, so it's asked for that one.
        await FitsAsync(page);
        await Button(page, "Yes, it's me").ClickAsync();
        await page.GetByLabel("Your password").FillAsync("four quiet otters swim");
        await FitsAsync(page);
        await Button(page, "Next").ClickAsync();
        if (width < 800)
        {
            Assert.StartsWith("otpauth://totp/Foyer:alex?", await Link(page, "Open my numbers app").GetAttributeAsync("href"), StringComparison.Ordinal);
            await FitsAsync(page);
            await Link(page, "It's on another phone").ClickAsync();
        }

        await Expect(page.GetByRole(AriaRole.Img, new() { Name = "The square for your numbers app" })).ToBeVisibleAsync();
        await page.GetByText("It can't see the square").ClickAsync();
        await FitsAsync(page);
        var secret = (await page.Locator("details code").TextContentAsync())!.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        await Link(page, "It says Foyer now").ClickAsync();
        await FitsAsync(page);
        await page.GetByLabel("The numbers it shows now").FillAsync(AppCodes.Show(secret, 0));
        await Button(page, "Save my password").ClickAsync();
        await Expect(page.Locator(".li", new() { HasText = "Your password" })).ToBeVisibleAsync();

        var (other, stopped) = await OpenAsync(width);
        async Task TypeAsync(string password)
        {
            await other.GetByLabel("Username").FillAsync("alex");
            await other.GetByLabel("Password").FillAsync(password);
            await Button(other, "Next").ClickAsync();
        }

        await other.GotoAsync(foyer.Address + "sign-in/other");
        await Link(other, "A password").ClickAsync();
        await FitsAsync(other);
        for (var n = 0; n < 4; n++)
        {
            await TypeAsync("four quiet otters sank");
            await Expect(other.GetByRole(AriaRole.Alert)).ToContainTextAsync("don't go together");
        }

        await TypeAsync("four quiet otters swim");
        await Expect(other.Locator("h1")).ToHaveTextAsync("Type the six numbers");
        await FitsAsync(other);
        await other.GetByLabel("The numbers it shows now").FillAsync("000000");
        await Button(other, "Sign in").ClickAsync();
        await Expect(other.Locator("h1")).ToHaveTextAsync("Wait one minute, then try again");
        await FitsAsync(other);
        // Their own computer or phone isn't held up by it.
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("#me > summary").ClickAsync();
        await Button(page, "Sign out").ClickAsync();
        await Link(page, "Another way").ClickAsync();
        await Link(page, "A password").ClickAsync();
        await page.GetByLabel("Username").FillAsync("alex");
        await page.GetByLabel("Password").FillAsync("four quiet otters swim");
        await Button(page, "Next").ClickAsync();
        await page.GetByLabel("The numbers it shows now").FillAsync(AppCodes.Show(secret, 1));
        await Button(page, "Sign in").ClickAsync();
        await Expect(page.Locator("#me > summary")).ToBeVisibleAsync();
        Assert.Empty(refused.Concat(stopped));
    }
}
