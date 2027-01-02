using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.RegularExpressions;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Accounts;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.IntegrationTests;

/// <summary>"Is it still you?" before what gives the most away (docs/design/accounts.md, step 6).</summary>
public sealed partial class ProviderTests
{
    /// <summary>As if they had shown who they are this long ago, in Foyer's own cookie as well.</summary>
    private static async Task LongAgoAsync(Arrangement foyer, Browser browser, TimeSpan ago)
    {
        await RunAsync(foyer.Database, $"UPDATE accounts.sessions SET proved_at = now() - interval '{(int)ago.TotalMinutes} minutes', made_at = now() - interval '{(int)ago.TotalMinutes} minutes'");
        foreach (var cookie in browser.Jar.Keys.Where(k => k.StartsWith("__Host-foyer.session", StringComparison.Ordinal)).ToList()) browser.Jar.TryRemove(cookie, out _);
        Assert.Equal("/people", (await browser.GoAsync("/people")).Path);
    }

    private static async Task<Guid> UnconfirmedAsync(Arrangement foyer, string name)
    {
        await RunAsync(foyer.Database, $"UPDATE home.sign_ins s SET unconfirmed = true FROM home.people p WHERE p.id = s.person_id AND p.name = '{name}'");
        return await PersonAsync(foyer, name);
    }

    private static Task<bool> IsConfirmedAsync(Arrangement foyer, Guid person) => AskAsync<bool>(foyer.Database, $"SELECT NOT unconfirmed FROM home.sign_ins WHERE person_id = '{person}'");

    /// <summary>On the page that asks, with a passkey. Where it leads.</summary>
    private static async Task<(string Path, HttpStatusCode Status, string Body)> YesItsMeAsync(Browser browser, MadeUpAuthenticator phone, string page)
    {
        var (token, to) = (TokenIn(page), WebUtility.HtmlDecode(Regex.Match(page, "name=\"to\" value=\"([^\"]+)\"").Groups[1].Value));
        var done = await PostAsync(browser, AccountPages.Still, token, ("to", to), ("answer", await StillAsync(browser, phone, token, AccountPages.GoingOn)));
        Assert.Equal(HttpStatusCode.Redirect, done.Status);
        return await browser.GoAsync(done.To!);
    }

    /// <summary>What was pressed isn't lost, and isn't done by itself either.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task A_form_pressed_too_late_is_kept_until_they_say_its_them(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var person = await UnconfirmedAsync(foyer, "Sam");
        var browser = await OnAPhoneAsync(foyer, phone);
        await LongAgoAsync(foyer, browser, TimeSpan.FromMinutes(11));
        var token = TokenIn((await browser.GoAsync("/people/new")).Body);

        // A form with a token that isn't good is never kept.
        await PostAsync(browser, "/people/sign-in/confirm", "nonsense", ("id", person.ToString()));
        Assert.DoesNotContain("__Host-foyer.form", browser.Jar.Keys);
        var pressed = await PostAsync(browser, "/people/sign-in/confirm", token, ("id", person.ToString()));
        Assert.Equal((HttpStatusCode.Redirect, AskingAgain.GoOn), (pressed.Status, pressed.To));
        Assert.DoesNotContain(person.ToString(), browser.Jar["__Host-foyer.form"], StringComparison.Ordinal);
        var asks = await browser.GoAsync(AskingAgain.GoOn);
        Assert.Equal(AccountPages.Still, asks.Path);
        Assert.Contains("say whose sign-in this is", asks.Body, StringComparison.Ordinal);
        Assert.False(await IsConfirmedAsync(foyer, person));

        var on = await YesItsMeAsync(browser, phone, asks.Body);
        Assert.Equal((AskingAgain.GoOn, HttpStatusCode.OK), (on.Path, on.Status));
        Assert.Contains("It hasn't been done yet", WebUtility.HtmlDecode(on.Body), StringComparison.Ordinal);
        Assert.False(await IsConfirmedAsync(foyer, person));
        Assert.DoesNotContain("__Host-foyer.form", browser.Jar.Keys);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(browser, "/people/sign-in/confirm", TokenIn(on.Body), ("id", person.ToString()))).Status);
        Assert.True(await IsConfirmedAsync(foyer, person));
        // For ten minutes it isn't asked again, and there's nothing left to go on with.
        await UnconfirmedAsync(foyer, "Sam");
        Assert.NotEqual(AskingAgain.GoOn, (await PostAsync(browser, "/people/sign-in/confirm", token, ("id", person.ToString()))).To);
        Assert.Equal("/", (await browser.GoAsync(AskingAgain.GoOn)).Path);
    }

    /// <summary>A shared browser, where somebody else signs in between.</summary>
    [Fact]
    public async Task A_kept_form_is_shown_to_nobody_else()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var sams = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam"));
        var person = await UnconfirmedAsync(foyer, "Sam");
        var browser = await OnAPhoneAsync(foyer, phone);
        await LongAgoAsync(foyer, browser, TimeSpan.FromMinutes(11));
        await PostAsync(browser, "/people/sign-in/confirm", TokenIn((await browser.GoAsync("/people/new")).Body), ("id", person.ToString()));
        var other = await OnAPhoneAsync(foyer, sams);
        await other.GoAsync("/");
        other.Jar["__Host-foyer.form"] = browser.Jar["__Host-foyer.form"];
        Assert.Equal("/", (await other.GoAsync(AskingAgain.GoOn)).Path);
    }

    /// <summary>The API refuses by itself, in words any client knows, whatever the pages do. Only some uses of a method may need it.</summary>
    [Fact]
    public async Task The_api_says_that_they_have_to_show_who_they_are()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var browser = await OnAPhoneAsync(foyer, phone);
        async Task<(HttpStatusCode Status, string Says)> MakeAsync(int role, string name)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Post, "/v1/people") { Content = JsonContent.Create(new { name, role }), Headers = { Authorization = new AuthenticationHeaderValue("Bearer", Access(await TokensAsync(foyer, browser))) } };
            using var got = await new Browser(foyer).Http.SendAsync(ask, Ct);
            return (got.StatusCode, got.Headers.WwwAuthenticate.ToString());
        }

        var (adult, child) = ((int)HouseholdRole.Adult, (int)HouseholdRole.Child);
        Assert.Equal(HttpStatusCode.OK, (await MakeAsync(adult, "Jo")).Status);
        await LongAgoAsync(foyer, browser, TimeSpan.FromMinutes(11));
        var (status, says) = await MakeAsync(adult, "Robin");
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("insufficient_user_authentication", says, StringComparison.Ordinal);
        Assert.Contains("max_age=\"600\"", says, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await MakeAsync(child, "Rose")).Status);
        Assert.Equal("Alex, Jo, Rose", await AskAsync<string>(foyer.Database, "SELECT string_agg(name, ', ' ORDER BY name) FROM home.people"));
    }

    /// <summary>What's only to be opened is asked for once in a day's half.</summary>
    [Fact]
    public async Task The_pages_that_run_Foyer_ask_after_twelve_hours()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await RunAsync(foyer.Database, "UPDATE accounts.accounts SET runs_foyer = true");
        var browser = await OnAPhoneAsync(foyer, phone);
        await LongAgoAsync(foyer, browser, TimeSpan.FromHours(11));
        Assert.Equal(("/running", HttpStatusCode.OK), (await browser.GoAsync("/running")) is var (p, s, _) ? (p, s) : default);
        await LongAgoAsync(foyer, browser, TimeSpan.FromHours(13));
        var asks = await browser.GoAsync("/running");
        Assert.Equal(AccountPages.Still, asks.Path);
        Assert.Contains("open the pages that run Foyer", asks.Body, StringComparison.Ordinal);
        Assert.Equal("/running", (await YesItsMeAsync(browser, phone, asks.Body)).Path);
    }

    /// <summary>Also where Prospera is in a container of its own, and whoever opens it is passed on to it. What Foyer's own pages ask its API for isn't asked about.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Opening_Prospera_asks_after_twelve_hours(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["prospera"], () => [new Prospera.Server.ProsperaModule()], null, Own(Public));
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await RunAsync(foyer.Database, "UPDATE home.parts SET let_in_only = false WHERE id = 'prospera'");
        await Arrangement.SettleAsync();
        var browser = await OnAPhoneAsync(foyer, phone);
        async Task<(HttpStatusCode Status, string Says)> AskAsAnAppAsync()
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, "/prospera/v1/me") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", Access(await TokensAsync(foyer, browser))) } };
            using var got = await new Browser(foyer).Http.SendAsync(ask, Ct);
            return (got.StatusCode, got.Headers.WwwAuthenticate.ToString());
        }

        await LongAgoAsync(foyer, browser, TimeSpan.FromHours(11));
        var opened = await browser.GoAsync("/prospera");
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.StartsWith("/prospera", opened.Path, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await AskAsAnAppAsync()).Status);

        await LongAgoAsync(foyer, browser, TimeSpan.FromHours(13));
        var asks = await browser.GoAsync("/prospera");
        Assert.Equal(AccountPages.Still, asks.Path);
        var (status, says) = await AskAsAnAppAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("max_age=\"43200\"", says, StringComparison.Ordinal);
        // Home isn't Prospera, and goes on showing its card.
        Assert.Equal(HttpStatusCode.OK, (await browser.GoAsync("/")).Status);
        Assert.StartsWith("/prospera", (await YesItsMeAsync(browser, phone, asks.Body)).Path, StringComparison.Ordinal);
    }

    /// <summary>A home that signs in elsewhere sees nothing of it.</summary>
    [Fact]
    public async Task Another_provider_asks_nothing_again()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        using var http = await foyer.SignInAsync("parent");
        using var gone = await http.GetAsync(AskingAgain.GoOn, Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    /// <summary>Every one that asks, by name. One that's added or lost is seen here.</summary>
    [Fact]
    public void What_asks_again_is_this()
    {
        var all = new[] { typeof(Foyer.Host.Auth.AuthSetup).Assembly, typeof(Prospera.Server.ProsperaModule).Assembly }.SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Cast<MemberInfo>().Prepend(t)).ToList();
        string[] Of<T>(Func<T, FreshFor> what) where T : Attribute => [.. all.SelectMany(m => m.GetCustomAttributes<T>(false).Select(a => $"{m.Name} {what(a)}")).Order(StringComparer.Ordinal)];
        Assert.Equal(
        [
            "AllowAssistant Assistant", "ApproveMerge WhoIsWho", "BankFeedAdd Bank", "BankFeedKey Bank", "BeginGoogle Calendar", "BeginMicrosoft365 Calendar", "ConfirmSignIn WhoIsWho", "CreateBankFeed Bank",
            "CreateCalendar Calendar", "MergePeople WhoIsWho", "MoveSignIn WhoIsWho", "SetBankFeedKey Bank",
        ], Of<FreshAttribute>(a => a.For));
        Assert.Equal(["AnswerAssistantAsk Assistant", "CreatePerson Adults", "UpdatePart LettingIn", "UpdatePerson Adults", "UpdatePersonAccess LettingIn"], Of<FreshSometimesAttribute>(a => a.For));
        // It's never the only thing asked of them.
        Assert.All(all.Where(m => m.IsDefined(typeof(FreshAttribute), false) || m.IsDefined(typeof(FreshSometimesAttribute), false)),
            m => Assert.True(m.IsDefined(typeof(AuthorizeAttribute), true) || m.DeclaringType?.IsDefined(typeof(AuthorizeAttribute), true) == true, m.Name));
    }
}
