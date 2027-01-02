using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;

namespace Foyer.IntegrationTests;

/// <summary>Where somebody is signed in, and ending it there (docs/design/accounts.md, step 5).</summary>
public sealed partial class ProviderTests
{
    private const string OnAComputer = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/149.0.0.0 Safari/537.36 Edg/149.0.0.0";

    /// <summary>A cookie is good by itself for minutes, and a token for ten. Whoever is put out is out of every page and the API in a second or two all the same, in every container, and nobody else is.</summary>
    [Theory]
    [InlineData(false, "one")]
    [InlineData(true, "one")]
    [InlineData(true, "others")]
    [InlineData(true, "signing out")]
    [InlineData(true, "passkey")]
    [InlineData(true, "recovery")]
    public async Task Whoever_is_put_out_is_out_at_once(bool split, string how)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var alex = await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex");
        var phone = await PasskeyOfAsync(foyer, alex);
        var browser = await OnAPhoneAsync(foyer, phone);
        var paper = await PaperOfAsync(foyer, browser, phone);
        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));
        var thief = new Browser(foyer);
        thief.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAComputer);
        Assert.Equal("/alpha/plan", (await SignInAsync(thief, second, "/alpha/plan")).Path);
        var (theirs, mine) = (Access(await TokensAsync(foyer, thief)), Access(await TokensAsync(foyer, browser)));
        Assert.Equal((Good, Good), (await ApiAsync(foyer, theirs), await ApiAsync(foyer, mine)));
        Assert.Equal("/alpha/plan", (await browser.GoAsync("/alpha/plan")).Path);

        var list = (await browser.GoAsync(AccountPages.SignedIn)).Body;
        switch (how)
        {
            case "one":
                Assert.Equal(AccountPages.SignedIn, (await PostAsync(browser, AccountPages.SignedIn + "/end", TokenIn(list), ("id", Regex.Match(list, "name=\"id\" value=\"([^\"]+)\"").Groups[1].Value))).To);
                break;
            case "others":
                Assert.Equal(AccountPages.SignedIn, (await PostAsync(browser, AccountPages.SignedIn + "/end-others", TokenIn(list))).To);
                break;
            case "signing out":
                await PostAsync(thief, "/signout", TokenIn((await thief.GoAsync("/alpha/plan")).Body));
                break;
            default:
                await TakeAwayAsync(how, foyer, browser, phone, IdOf(second), paper[0]);
                break;
        }

        var since = Stopwatch.StartNew();
        while (await ApiAsync(foyer, theirs) != Bad || (await thief.GoAsync("/alpha/plan")).Path == "/alpha/plan") Assert.True(since.Elapsed < TimeSpan.FromSeconds(4), $"Still in after {since.Elapsed}.");
        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync("/")).Path);
        if (how == "recovery")
        {
            Assert.Equal(Bad, await ApiAsync(foyer, mine));
            return;
        }

        Assert.Equal(Good, await ApiAsync(foyer, mine));
        foreach (var page in new[] { "/", "/alpha/plan", AccountPages.Account }) Assert.Equal(page, (await browser.GoAsync(page)).Path);
    }

    /// <summary>After a recovery the others are out until it's said that nothing is lost. Then what they had is good again.</summary>
    [Fact]
    public async Task Those_who_stand_again_after_a_recovery_are_in_at_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, true, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var browser = await OnAPhoneAsync(foyer, phone);
        var paper = await PaperOfAsync(foyer, browser, phone);
        var token = Access(await TokensAsync(foyer, browser));
        var back = await OnAPhoneAsync(foyer);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(back, "alex", paper[0])).To);
        await UntilAsync(async () => await ApiAsync(foyer, token) == Bad);
        var page = (await back.GoAsync(AgainPages.Again)).Body;
        Assert.Equal(CodesPages.Codes, (await PostAsync(back, AgainPages.Again, TokenIn(page), ("answer", new MadeUpAuthenticator("foyer.home.example").Make(OptionsIn(page), Public)))).To);
        await WriteDownAsync(back, "/");
        Assert.Equal("/", (await PostAsync(back, AgainPages.Lost, TokenIn((await back.GoAsync(AgainPages.Lost)).Body))).To);
        await UntilAsync(async () => await ApiAsync(foyer, token) == Good);
    }

    private static async Task UntilAsync(Func<Task<bool>> isSo)
    {
        var since = Stopwatch.StartNew();
        while (!await isSo()) Assert.True(since.Elapsed < TimeSpan.FromSeconds(4), $"Not after {since.Elapsed}.");
    }

    /// <summary>Each place by what people call it, this one first and not to be ended here. Nobody ends another account's, and the page lets nothing in.</summary>
    [Fact]
    public async Task Somebody_sees_where_theyre_signed_in_and_ends_one()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var browser = await OnAPhoneAsync(foyer, phone);
        var computer = new Browser(foyer);
        computer.Http.DefaultRequestHeaders.UserAgent.ParseAdd(OnAComputer);
        await SignInAsync(computer, phone, AccountPages.Account);
        var sam = await OnAPhoneAsync(foyer, await PasskeyOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam")));

        await StrictAsync(browser, AccountPages.SignedIn, AccountPages.Ask);
        Assert.Contains($"href=\"{AccountPages.SignedIn}\"", (await browser.GoAsync(AccountPages.Account)).Body, StringComparison.Ordinal);
        var list = (await browser.GoAsync(AccountPages.SignedIn)).Body;
        Assert.Matches("You're using this one|You&#x27;re using this one", list);
        Assert.Contains("Windows computer, Edge", list, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(list, "name=\"id\""));
        var id = Regex.Match(list, "name=\"id\" value=\"([^\"]+)\"").Groups[1].Value;

        var theirs = (await sam.GoAsync(AccountPages.SignedIn)).Body;
        await PostAsync(sam, AccountPages.SignedIn + "/end", TokenIn(theirs), ("id", id));
        Assert.Equal(AccountPages.SignedIn, (await computer.GoAsync(AccountPages.SignedIn)).Path);
        // This one is left by signing out.
        var here = await AskAsync<Guid>(foyer.Database, $"SELECT id FROM accounts.sessions WHERE id <> '{id}' AND account_id = (SELECT id FROM accounts.accounts WHERE username = 'alex')");
        await PostAsync(browser, AccountPages.SignedIn + "/end", TokenIn(list), ("id", here.ToString()));
        Assert.Equal(AccountPages.SignedIn, (await browser.GoAsync(AccountPages.SignedIn)).Path);

        await PostAsync(browser, AccountPages.SignedIn + "/end", TokenIn(list), ("id", id));
        var (at, _, page) = await computer.GoAsync(AccountPages.Account);
        Assert.Equal(SignInPages.SignIn, at);
        // And that browser is a stranger's again.
        Assert.DoesNotContain("Alex", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Windows computer", (await browser.GoAsync(AccountPages.SignedIn)).Body, StringComparison.Ordinal);
    }
}
