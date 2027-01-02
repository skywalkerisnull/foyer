using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>Somebody's own account: their ways in, and being asked each time whether it's still them.</summary>
public sealed partial class ProviderTests
{
    /// <summary>The one thing that's asked again, as its page asks it.</summary>
    private static async Task<string> StillAsync(Browser browser, MadeUpAuthenticator phone, string token, string what) => phone.Answer((await PostAsync(browser, AccountPages.Ask, token, ("what", what))).Body, Public);

    /// <summary>The place on the page where the browser reads what to make one from.</summary>
    private static string OptionsIn(string page) => WebUtility.HtmlDecode(Regex.Match(page, "data-options=\"([^\"]+)\"").Groups[1].Value);

    private static Task<string> WaysAsync(Arrangement foyer) => AskAsync<string>(foyer.Database, "SELECT string_agg(name, ', ' ORDER BY made_at) FROM accounts.passkeys");

    private static async Task<(Arrangement Foyer, Browser Browser, MadeUpAuthenticator Phone)> SignedInAsync(Services services)
    {
        var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var browser = new Browser(foyer);
        browser.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAPhone);
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await SignInAsync(browser, phone, "/");
        return (foyer, browser, phone);
    }

    private static async Task<MadeUpAuthenticator> AddWayAsync(Browser browser, MadeUpAuthenticator phone, string token)
    {
        var page = await PostAsync(browser, AccountPages.Add, token, ("answer", await StillAsync(browser, phone, token, AccountPages.Adding)));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, AccountPages.Passkeys, token, ("answer", made.Make(OptionsIn(page.Body), Public)))).To);
        return made;
    }

    private static string IdOf(MadeUpAuthenticator phone) => System.Buffers.Text.Base64Url.EncodeToString(phone.Id);

    [Fact]
    public async Task Somebody_adds_renames_and_removes_a_way_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        Assert.Contains("href=\"/account\" hx-boost=\"false\"", (await browser.GoAsync("/")).Body, StringComparison.Ordinal);
        var page = (await browser.GoAsync("/account")).Body;
        foreach (var says in new[] { "Your ways in", "<strong>Alex's phone</strong><small>Used today</small>", "Your username: <strong>alex</strong>", "Add another way" }) Assert.Contains(says, WebUtility.HtmlDecode(page), StringComparison.Ordinal);
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);

        // Its only way in stays.
        Assert.Contains("only way in", (await browser.GoAsync($"/account/passkeys/{IdOf(phone)}/remove")).Body, StringComparison.Ordinal);
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, $"/account/passkeys/{IdOf(phone)}/remove", token, ("answer", await StillAsync(browser, phone, token, AccountPages.Removing(IdOf(phone)))))).To);
        Assert.Equal("Alex's phone", await WaysAsync(foyer));

        var second = await AddWayAsync(browser, phone, token);
        await AddWayAsync(browser, second, token);
        Assert.Equal("Alex's phone, iPhone, iPhone 2", await WaysAsync(foyer));
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, $"/account/passkeys/{IdOf(second)}", token, ("name", " Kitchen <laptop> "))).To);
        Assert.Contains("Kitchen &lt;laptop&gt;", (await browser.GoAsync("/account")).Body, StringComparison.Ordinal);
        foreach (var wrong in new[] { "", "  ", new string('a', AccountRules.NameMax + 1) }) Assert.EndsWith("?wrong=1", (await PostAsync(browser, $"/account/passkeys/{IdOf(second)}", token, ("name", wrong))).To, StringComparison.Ordinal);

        // The lost one goes, and whoever has it is out. Here they stay in.
        var lost = new Browser(foyer);
        await SignInAsync(lost, second, "/");
        Assert.Equal(AccountPages.Account, (await PostAsync(browser, $"/account/passkeys/{IdOf(second)}/remove", token, ("answer", await StillAsync(browser, phone, token, AccountPages.Removing(IdOf(second)))))).To);
        Assert.Equal("Alex's phone, iPhone 2", await WaysAsync(foyer));
        Assert.Equal("/account", (await browser.GoAsync("/account")).Path);
        Assert.Equal(SignInPages.SignIn, (await lost.GoAsync("/account")).Path);
        Assert.Contains("<h1>Sign in to Foyer</h1>", (await lost.GoAsync("/account")).Body, StringComparison.Ordinal);
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.sessions WHERE ended_at IS NULL"));
    }

    /// <summary>However lately they signed in: a script in another page could wait for that. And an answer given for one thing is good for no other, nor twice, nor anybody else's.</summary>
    [Fact]
    public async Task Every_change_to_the_ways_in_asks_who_it_is_each_time()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        var second = await AddWayAsync(browser, phone, token);
        var (sam, its) = (new Browser(foyer), await PasskeyOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult)));
        await SignInAsync(sam, its, "/");
        var (sams, remove) = (TokenIn((await sam.GoAsync(AccountPages.Add)).Body), $"/account/passkeys/{IdOf(second)}/remove");

        async Task RefusedAsync(string to, string answer) => Assert.EndsWith("?wrong=1", (await PostAsync(browser, to, token, ("answer", answer))).To, StringComparison.Ordinal);
        foreach (var to in new[] { AccountPages.Add, remove })
        {
            await RefusedAsync(to, "");
            await RefusedAsync(to, "{}");
            // For the other thing, and for another of theirs.
            await RefusedAsync(to, await StillAsync(browser, phone, token, to == remove ? AccountPages.Adding : AccountPages.Removing(IdOf(second))));
            await RefusedAsync(to, await StillAsync(browser, phone, token, AccountPages.Removing(IdOf(phone))));
            // Somebody else's finger on this phone.
            await RefusedAsync(to, await StillAsync(browser, its, token, to == remove ? AccountPages.Removing(IdOf(second)) : AccountPages.Adding));
        }

        // What signing in is asked with isn't what this is.
        await RefusedAsync(AccountPages.Add, phone.Answer((await PostAsync(browser, SignInPages.Ask, TokenIn((await browser.GoAsync(SignInPages.Other)).Body))).Body, Public));
        // Given twice, with a copy of the cookie.
        var answer = await StillAsync(browser, phone, token, AccountPages.Adding);
        var cookie = browser.Jar[Passkeys.Cookie("again")];
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(browser, AccountPages.Add, token, ("answer", answer))).Status);
        browser.Jar[Passkeys.Cookie("again")] = cookie;
        await RefusedAsync(AccountPages.Add, answer);
        // One's own answer, in somebody else's session.
        answer = await StillAsync(browser, phone, token, AccountPages.Adding);
        sam.Jar[Passkeys.Cookie("again")] = browser.Jar[Passkeys.Cookie("again")];
        Assert.Equal("/account/add?wrong=1", (await PostAsync(sam, AccountPages.Add, sams, ("answer", answer))).To);
        // Made without having been asked: this browser was given nothing to make one from.
        browser.Jar.TryRemove(Passkeys.Cookie("make"), out var _);
        await RefusedAsync(AccountPages.Passkeys, new MadeUpAuthenticator("foyer.home.example").Make((await InAsync(foyer, async s => await s.GetRequiredService<Passkeys>().AskToMakeAsync(new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = s }, (await s.GetRequiredService<AccountManager>().FindByIdAsync((await AskAsync<Guid>(foyer.Database, "SELECT id FROM accounts.accounts WHERE name = 'Alex'")).ToString()))!))), Public));

        // Another's passkey isn't there for them, whatever they ask.
        foreach (var at in new[] { $"/account/passkeys/{IdOf(phone)}", $"/account/passkeys/{IdOf(phone)}/remove", "/account/passkeys/!!", "/account/passkeys/AAAA" }) Assert.Equal(AccountPages.Account, (await sam.GoAsync(at)).Path);
        await PostAsync(sam, $"/account/passkeys/{IdOf(phone)}", sams, ("name", "Mine"));
        Assert.Equal(AccountPages.Account, (await PostAsync(sam, $"/account/passkeys/{IdOf(phone)}/remove", sams, ("answer", await StillAsync(sam, its, sams, AccountPages.Removing(IdOf(phone)))))).To);
        Assert.Equal("Alex's phone, iPhone, Alex's phone", await WaysAsync(foyer));
    }

    /// <summary>Two windows, each removing the other of the last two.</summary>
    [Fact]
    public async Task One_way_in_always_stays()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));
        var account = await InAsync(foyer, async s => await s.GetRequiredService<AccountManager>().FindByIdAsync((await AskAsync<Guid>(foyer.Database, "SELECT id FROM accounts.accounts")).ToString()));
        await Task.WhenAll(new[] { phone, second }.Select(p => InAsync(foyer, async s =>
        {
            var db = s.GetRequiredService<AccountsDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await s.GetRequiredService<AccountSessions>().LockAsync(account!.Id, Ct);
            var done = await s.GetRequiredService<Passkeys>().RemoveAsync(account!, p.Id, Ct);
            await transaction.CommitAsync(Ct);
            return done;
        })));
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
    }

    /// <summary>It's for whoever has the account's own session in this browser: not a token, not Foyer's cookie alone, and not one from a page of another site.</summary>
    [Fact]
    public async Task The_account_is_only_for_whose_it_is()
    {
        var (foyer, browser, _) = await SignedInAsync(services);
        await using var _ = foyer;
        var access = Access(await TokensAsync(foyer, browser));
        var stranger = new Browser(foyer);
        stranger.Http.DefaultRequestHeaders.Authorization = new("Bearer", access);
        Assert.Equal("/sign-in?to=%2Faccount", (await stranger.Http.GetAsync("/account", Ct)).Headers.Location!.OriginalString);
        foreach (var to in new[] { AccountPages.Add, AccountPages.Ask, AccountPages.Passkeys, AccountPages.Passkeys + "/AAAA", AccountPages.Passkeys + "/AAAA/remove" })
        {
            Assert.Equal((to, "/sign-in?to=%2Faccount"), (to, (await PostAsync(stranger, to, "")).To));
            Assert.Equal((to, HttpStatusCode.BadRequest), (to, (await PostAsync(browser, to, "")).Status));
        }

        // Somebody with an account and no place in the home can still look after it.
        var guest = new Browser(foyer);
        var its = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Jo", null));
        Assert.Equal(AccountPages.Account, (await SignInAsync(guest, its, "/account")).Path);
        // Foyer's own cookie, without the account's.
        browser.Jar.TryRemove(AccountSessions.Cookie, out var _);
        Assert.Equal(SignInPages.SignIn, (await browser.GoAsync("/account")).Path);
        Assert.Equal("/people", (await browser.GoAsync("/people")).Path);
    }

    [Fact]
    public async Task The_account_pages_let_nothing_in()
    {
        var (foyer, browser, phone) = await SignedInAsync(services);
        await using var _ = foyer;
        var token = TokenIn((await browser.GoAsync(AccountPages.Add)).Body);
        var second = await AddWayAsync(browser, phone, token);
        await PostAsync(browser, $"/account/passkeys/{IdOf(second)}", token, ("name", "<b>\" onload=\"x"));
        foreach (var path in new[] { "/account", "/account/add", "/account/add?wrong=1", $"/account/passkeys/{IdOf(second)}", $"/account/passkeys/{IdOf(second)}?wrong=1", $"/account/passkeys/{IdOf(second)}/remove", $"/account/passkeys/{IdOf(second)}/remove?wrong=1" })
        {
            await StrictAsync(browser, path, AccountPages.Ask);
            Assert.DoesNotContain("<b>", (await browser.GoAsync(path)).Body, StringComparison.Ordinal);
        }

        // The one page that answers a form.
        using var form = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("answer", await StillAsync(browser, phone, token, AccountPages.Adding))]);
        using var got = await browser.Http.PostAsync(AccountPages.Add, form, Ct);
        Assert.StartsWith($"default-src 'none'; script-src {Public}/_foyer/strict/js/accounts.js;", got.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }
}
