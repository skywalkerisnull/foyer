using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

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

    /// <summary>A live page is asked who it is once, as it's opened. When its session ends it hears nothing more, in every part that has one and however it's connected, and nobody else's is cut off.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task A_live_page_is_cut_off_when_its_session_ends(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["mise", "feeding", "prospera", "potager", "tablinum"],
            () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var hubs = (split ? new[] { "foyer", "mise", "feeding", "prospera", "potager", "tablinum" } : ["foyer"]).SelectMany(c => ((IEndpointRouteBuilder)(c == "foyer" ? foyer.Front : foyer.Of(c))).DataSources.SelectMany(d => d.Endpoints))
            .OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<HubMetadata>() is not null && !e.RoutePattern.RawText!.EndsWith("/negotiate", StringComparison.Ordinal)).Select(e => "/" + e.RoutePattern.RawText!.Trim('/')).Distinct().ToList();
        Assert.True(hubs.Count >= 2, string.Join(' ', hubs));
        var (here, there) = (await OnAPhoneAsync(foyer, phone), await OnAPhoneAsync(foyer, phone));
        await there.GoAsync("/");
        await here.GoAsync("/");
        string Cookies(Browser of) => string.Join("; ", of.Jar.Select(c => $"{c.Key}={c.Value}"));
        var open = new List<(string What, HubConnection Hub, TaskCompletionSource Cut, bool Ends)>();
        foreach (var at in hubs)
            foreach (var way in new[] { HttpTransportType.WebSockets, HttpTransportType.LongPolling, HttpTransportType.ServerSentEvents })
                foreach (var (whose, ends) in new[] { (there, true), (here, false) })
                {
                    var hub = new HubConnectionBuilder().WithUrl(new Uri(foyer.Address, at), way, o => o.Headers["Cookie"] = Cookies(whose)).Build();
                    var cut = new TaskCompletionSource();
                    hub.Closed += _ => { cut.TrySetResult(); return Task.CompletedTask; };
                    await hub.StartAsync(Ct);
                    open.Add(($"{at} {way}", hub, cut, ends));
                }

        try
        {
            var list = (await here.GoAsync(AccountPages.SignedIn)).Body;
            await PostAsync(here, AccountPages.SignedIn + "/end-others", TokenIn(list));
            foreach (var (what, _, cut, _) in open.Where(o => o.Ends)) Assert.True(await Task.WhenAny(cut.Task, Task.Delay(TimeSpan.FromSeconds(10), Ct)) == cut.Task, what + " goes on.");
            Assert.All(open.Where(o => !o.Ends), o => Assert.Equal((o.What, HubConnectionState.Connected), (o.What, o.Hub.State)));
        }
        finally
        {
            foreach (var (_, hub, _, _) in open) await hub.DisposeAsync();
        }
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
