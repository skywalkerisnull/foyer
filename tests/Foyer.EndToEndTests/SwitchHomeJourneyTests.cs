using Foyer.Tests;
using Microsoft.Playwright;
using Npgsql;
using static Microsoft.Playwright.Assertions;

namespace Foyer.EndToEndTests;

/// <summary>Somebody in two homes, in one browser (docs/design/homes-apart/switching.md).</summary>
public class SwitchHomeJourneyTests(Services services, Browser browser)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private const string Add = "**/alpha/notes/add";
    private const string Saved = "async () => { let all = 0; for (const name of await caches.keys()) if (name.startsWith('foyer-pages')) all += (await (await caches.open(name)).keys()).length; return all; }";
    private const string Waiting = "() => Object.entries(localStorage).filter(([k]) => k.startsWith('foyer.outbox')).reduce((n, [, v]) => n + JSON.parse(v).length, 0)";

    /// <summary>A Foyer with a second home, and Alex's browser with the first open.</summary>
    private async Task<(Arrangement Foyer, IPage Page, Guid Second)> MadeAsync(bool script = true)
    {
        var foyer = await Arrangement.StartAsync(services, split: false);
        using (await foyer.SignInAsync("alex")) { }
        var second = await SecondHome.BeginAsync(foyer, "The Shack", Ct);
        await SecondHome.AddAsync(foyer, "alex", second, adult: true, Ct);
        var context = await browser.Chromium.NewContextAsync(new() { JavaScriptEnabled = script, ViewportSize = new() { Width = 390, Height = 844 } });
        context.SetDefaultTimeout(10_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync(foyer.Address.ToString());
        await page.Locator("input[name=username]").FillAsync("alex");
        await page.Locator("input[type=submit], button[type=submit]").First.ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Which home?");
        await page.GetByRole(AriaRole.Button, new() { Name = "Home", Exact = true }).ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        return (foyer, page, second);
    }

    /// <summary>From the menu, as somebody would.</summary>
    private static async Task SwitchAsync(IPage page, string to)
    {
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Switch home" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = to }).ClickAsync();
        await page.Locator("#me > summary").ClickAsync();
        await Expect(page.Locator("#me .who small")).ToHaveTextAsync(to);
        await page.Locator("#me > summary").ClickAsync();
    }

    /// <summary>Kept to be sent, and not sent yet: the server has too much to do, until the test lets it through.</summary>
    private static async Task KeepAsync(IPage page, string text)
    {
        await page.Context.RouteAsync(Add, r => r.FulfillAsync(new() { Status = 429 }));
        await page.EvaluateAsync("text => { foyer.queue('/alpha/notes/add', [['text', text]], 'A note'); }", text);
    }

    private static async Task<List<string>> NotesAsync(Arrangement foyer)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var ask = data.CreateCommand("SELECT text FROM alpha.notes ORDER BY id");
        await using var rows = await ask.ExecuteReaderAsync(Ct);
        var notes = new List<string>();
        while (await rows.ReadAsync(Ct)) notes.Add(rows.GetString(0));
        return notes;
    }

    [Fact]
    public async Task A_tab_of_the_other_home_keeps_what_was_typed_and_saves_it_there_after_switching_back()
    {
        var (foyer, first, _) = await MadeAsync();
        await using var __ = foyer;
        await first.GotoAsync(new Uri(foyer.Address, "/alpha/notes").ToString());
        await first.GetByLabel("Note").FillAsync("Typed at home");
        var other = await first.Context.NewPageAsync();
        await other.GotoAsync(foyer.Address.ToString());
        await SwitchAsync(other, "The Shack");

        await first.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        var says = first.Locator("#other-home");
        await Expect(says).ToContainTextAsync("You're in The Shack now. This page is from Home, so nothing was saved.");
        await Expect(first.GetByLabel("Note")).ToHaveValueAsync("Typed at home");
        Assert.Empty(await NotesAsync(foyer));
        // A page it looks for by itself, and isn't given either, doesn't take the button away.
        Assert.Equal(409, await first.EvaluateAsync<int>("async () => (await fetch('/alpha/plan', { headers: { 'X-Foyer-Live': '1' } })).status"));
        await first.WaitForTimeoutAsync(200);

        await says.GetByRole(AriaRole.Button, new() { Name = "Switch back to Home and save" }).ClickAsync();
        await Expect(first.Locator("#main")).ToContainTextAsync("Typed at home");
        await Expect(says).ToHaveCountAsync(0);
        Assert.Equal(["Typed at home"], await NotesAsync(foyer));

        // Now it's the other tab that's behind: a link there shows nothing of this home, and the page stays.
        await other.GetByRole(AriaRole.Link, new() { Name = "Calendar" }).First.ClickAsync();
        await Expect(other.Locator("#other-home")).ToContainTextAsync("You're in Home now. This page is from The Shack.");
        await Expect(other.Locator("#other-home").GetByRole(AriaRole.Button)).ToHaveTextAsync("Switch back to The Shack");
        await other.Locator("#other-home").GetByRole(AriaRole.Link, new() { Name = "Go to Home" }).ClickAsync();
        await other.Locator("#me > summary").ClickAsync();
        await Expect(other.Locator("#me .who small")).ToHaveTextAsync("Home");
    }

    [Fact]
    public async Task Without_a_script_its_a_page_with_the_same_buttons()
    {
        var (foyer, first, _) = await MadeAsync(script: false);
        await using var __ = foyer;
        await first.GotoAsync(new Uri(foyer.Address, "/alpha/notes").ToString());
        await first.GetByLabel("Note").FillAsync("Typed at home");
        var other = await first.Context.NewPageAsync();
        await other.GotoAsync(foyer.Address.ToString());
        await SwitchAsync(other, "The Shack");

        await first.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await Expect(first.Locator("h1")).ToHaveTextAsync("You're in The Shack now");
        await Expect(first.Locator("main")).ToContainTextAsync("Typed at home");
        await first.GetByRole(AriaRole.Button, new() { Name = "Switch back to Home" }).ClickAsync();
        await Expect(first.Locator("h1")).ToHaveTextAsync("You're in Home again");
        Assert.Empty(await NotesAsync(foyer));
        await first.GetByRole(AriaRole.Button, new() { Name = "Save it in Home" }).ClickAsync();
        await Expect(first.Locator("#main")).ToContainTextAsync("Typed at home");
        Assert.Equal(["Typed at home"], await NotesAsync(foyer));
    }

    /// <summary>A change waits for its own home, saved pages are the open home's, and nothing of the other is shown with no connection either.</summary>
    [Fact]
    public async Task What_the_phone_keeps_is_kept_by_home()
    {
        var (foyer, page, second) = await MadeAsync();
        await using var __ = foyer;
        await page.EvaluateAsync("() => navigator.serviceWorker.ready.then(() => { foyer.save(false); })");
        await page.UntilAsync("async () => !!await (await caches.open('foyer-pages-v1')).match('/')");
        await KeepAsync(page, "Kept at home");
        page.Dialog += (_, asks) => { Assert.Contains("waits until you come back", asks.Message, StringComparison.Ordinal); _ = asks.AcceptAsync(); };
        await SwitchAsync(page, "The Shack");
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("1 change waits for another home, and goes once you open that one.");
        // Nothing stands in its way now but the home.
        await page.Context.UnrouteAsync(Add);
        await page.EvaluateAsync("() => window.dispatchEvent(new Event('online'))");
        await Expect(page.Locator("#sync-bar")).Not.ToContainTextAsync("A note");
        Assert.Empty(await NotesAsync(foyer));
        Assert.Equal(1, await page.EvaluateAsync<int>(Waiting));

        await page.EvaluateAsync("() => { foyer.save(false); }");
        await page.UntilAsync("async id => { for (const name of await caches.keys()) if (name.startsWith('foyer-pages-v1.' + id) && await (await caches.open(name)).match('/')) return true; return false; }", second.ToString("N"));
        // Of each home its own, as the page itself says it.
        Assert.True(await page.EvaluateAsync<bool>("""
            async () => {
              for (const name of (await caches.keys()).filter(n => n.startsWith('foyer-pages-v1')))
                for (const request of await (await caches.open(name)).keys()) {
                  const text = await (await (await caches.open(name)).match(request)).text(), said = /name="foyer-home" content="([^"]*)"/.exec(text)?.[1];
                  if (said !== undefined && 'foyer-pages-v1' + (said.split(' ')[1] ?? '') !== name) return false;
                }
              return true;
            }
            """));
        await page.Context.SetOfflineAsync(true);
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("#offline-bar")).ToBeVisibleAsync();
        Assert.StartsWith(second.ToString(), await page.Locator("meta[name=foyer-home]").GetAttributeAsync("content"), StringComparison.Ordinal);
        // The page comes back by itself.
        await page.Context.SetOfflineAsync(false);
        await Expect(page.Locator("#offline-bar")).ToBeHiddenAsync(new() { Timeout = 20_000 });

        await SwitchAsync(page, "Home");
        await page.WaitForFunctionAsync("() => (localStorage.getItem('foyer.outbox') ?? '[]') === '[]'");
        Assert.Equal(["Kept at home"], await NotesAsync(foyer));
    }

    /// <summary>Another tab may switch between two of the questions that sending asks.</summary>
    [Fact]
    public async Task A_change_refused_as_another_home_opens_just_then_goes_on_waiting()
    {
        var (foyer, page, second) = await MadeAsync();
        await using var __ = foyer;
        var asked = 0;
        await page.Context.RouteAsync(Add, r =>
        {
            Interlocked.Increment(ref asked);
            return r.FulfillAsync(new() { Status = 409, ContentType = "application/json", Headers = new Dictionary<string, string> { ["X-Foyer"] = "1", ["X-Foyer-Other-Home"] = "1" }, Body = $"{{\"now\":{{\"id\":\"{second}\",\"name\":\"The Shack\"}},\"page\":null}}" });
        });
        await page.EvaluateAsync("() => { foyer.queue('/alpha/notes/add', [['text', 'Kept at home']], 'A note'); window.dispatchEvent(new Event('online')); }");
        await Expect(page.Locator("#other-home")).ToBeVisibleAsync();
        Assert.NotEqual(0, asked);
        Assert.Equal(1, await page.EvaluateAsync<int>(Waiting));
        await Expect(page.Locator("#sync-bar")).Not.ToContainTextAsync("Couldn't save");
    }

    [Fact]
    public async Task Put_out_of_a_home_the_phone_lets_go_of_what_it_kept_and_says_what_wasnt_sent()
    {
        var (foyer, page, second) = await MadeAsync();
        await using var __ = foyer;
        await SwitchAsync(page, "The Shack");
        await page.EvaluateAsync("() => navigator.serviceWorker.ready.then(() => { foyer.save(false); })");
        await page.UntilAsync("async id => (await caches.keys()).some(name => name.startsWith('foyer-pages-v1.' + id))", second.ToString("N"));
        await KeepAsync(page, "For the shack");
        page.Dialog += (_, asks) => _ = asks.AcceptAsync();
        await using (var data = NpgsqlDataSource.Create(foyer.Database))
        {
            await using var ends = data.CreateCommand("UPDATE home.memberships SET ends_on = '2020-01-01' WHERE household_id = $1");
            ends.Parameters.Add(new() { Value = second });
            await ends.ExecuteNonQueryAsync(Ct);
        }

        SecondHome.Tell(foyer, second);
        await page.Context.UnrouteAsync(Add);
        await page.GotoAsync(foyer.Address.ToString());
        await Expect(page.Locator("#sync-bar")).ToContainTextAsync("Couldn't save “A note”. You aren't in the home it was for any more.");
        await page.UntilAsync("async id => !(await caches.keys()).some(name => name.includes(id)) && !Object.keys(localStorage).some(key => key.includes(id))", second.ToString("N"));
        await page.GetByRole(AriaRole.Button, new() { Name = "Open your home" }).ClickAsync();
        await Expect(page.Locator("#switcher")).ToBeVisibleAsync();
        // In one home now, so there's no more talk of homes.
        await Expect(page.GetByText("Switch home")).ToHaveCountAsync(0);
        Assert.Empty(await NotesAsync(foyer));
    }

    [Fact]
    public async Task Signing_out_clears_every_homes_from_the_phone()
    {
        var (foyer, page, _) = await MadeAsync();
        await using var __ = foyer;
        var said = new List<string>();
        page.Dialog += (_, asks) => { said.Add(asks.Message); _ = asks.AcceptAsync(); };
        await page.EvaluateAsync("() => navigator.serviceWorker.ready.then(() => { foyer.save(false); })");
        await page.UntilAsync("async () => !!await (await caches.open('foyer-pages-v1')).match('/')");
        await KeepAsync(page, "Kept at home");
        await SwitchAsync(page, "The Shack");
        Assert.NotEqual(0, await page.EvaluateAsync<int>(Saved));
        await page.Locator("#me > summary").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await page.WaitForURLAsync(url => !url.StartsWith(foyer.Address.ToString(), StringComparison.Ordinal));
        Assert.Contains(said, s => s.Contains("Signing out now loses it", StringComparison.Ordinal));
        await page.GotoAsync(new Uri(foyer.Address, "/_foyer/offline.html").ToString());
        Assert.Equal(0, await page.EvaluateAsync<int>(Waiting));
        Assert.Equal(0, await page.EvaluateAsync<int>(Saved));
    }
}
