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

    private static async Task BeginAsync(IPage page, Arrangement foyer)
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
        await Expect(page.Locator("#me > summary")).ToBeVisibleAsync();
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
        await Expect(page.Locator(".li")).ToHaveCountAsync(2);

        await page.GetByRole(AriaRole.Link, new() { Name = "Change Android phone", Exact = true }).ClickAsync();
        await page.GetByLabel("What you call it").FillAsync("The lost one");
        await Button(page, "Save").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Change The lost one" }).ClickAsync();
        await FitsAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Remove it" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("You're about to remove The lost one, so Foyer checks first.");
        await Button(page, "Yes, it's me").ClickAsync();
        await Expect(page.Locator(".li")).ToHaveCountAsync(1);
        await Expect(page.Locator(".li")).ToContainTextAsync("Android phone 2");
        Assert.Empty(refused);
    }
}
