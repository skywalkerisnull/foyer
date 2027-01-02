using System.Net;
using System.Text.RegularExpressions;
using Foyer.Host.Accounts;
using Foyer.Host.Data;
using Foyer.Tests;

namespace Foyer.IntegrationTests;

/// <summary>A code from paper, and who else has what (docs/design/accounts.md): somebody else with the phone, or with the paper.</summary>
public sealed partial class ProviderTests
{
    /// <summary>As if all of it had been this long ago.</summary>
    private static Task AgoAsync(Arrangement foyer, int minutes) => RunAsync(foyer.Database, string.Join(';', new[]
    {
        ("accounts", "recovered_at"), ("accounts", "recovery_began"), ("accounts", "recovery_left"), ("passkeys", "made_at"), ("recovery_codes", "made_at"), ("sessions", "made_at"), ("authenticator_keys", "made_at"), ("passwords_aside", "made_at"),
    }.Select(c => $"UPDATE accounts.{c.Item1} SET {c.Item2} = {c.Item2} - interval '{minutes} minutes'")));

    private static async Task<MadeUpAuthenticator> NewWayAsync(Browser back)
    {
        var page = (await back.GoAsync(AgainPages.Again)).Body;
        var made = new MadeUpAuthenticator("foyer.home.example");
        Assert.Equal(CodesPages.Codes, (await PostAsync(back, AgainPages.Again, TokenIn(page), ("answer", made.Make(OptionsIn(page), Public)))).To);
        return made;
    }

    private static async Task<(HttpStatusCode Status, string Body)> TryAsync(Browser browser, MadeUpAuthenticator phone)
    {
        var token = TokenIn((await browser.GoAsync(SignInPages.SignIn)).Body);
        var got = await PostAsync(browser, SignInPages.SignIn, token, ("answer", phone.Answer((await PostAsync(browser, SignInPages.Ask, token)).Body, Public)), ("to", "/account"));
        return (got.Status, WebUtility.HtmlDecode(got.Body));
    }

    private static async Task<(Arrangement Foyer, Browser Browser, MadeUpAuthenticator Phone, string[] Paper, App App)> WithPaperAsync(Services services)
    {
        var foyer = await Arrangement.StartAsync(services, false, null, Own(Public));
        var (alex, app) = await WithPasswordAsync(foyer, "Alex", Sentence);
        var phone = await PasskeyOfAsync(foyer, alex);
        var browser = await OnAPhoneAsync(foyer, phone);
        return (foyer, browser, phone, await PaperOfAsync(foyer, browser, phone), app);
    }

    /// <summary>Whoever has the lost phone, and knows the password, can't come in between and take the new codes for themselves.</summary>
    [Fact]
    public async Task While_somebody_gets_back_in_nothing_else_opens_the_account()
    {
        var (foyer, _, phone, paper, _) = await WithPaperAsync(services);
        await using var foyers = foyer;
        var back = await OnAPhoneAsync(foyer);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(back, "alex", paper[0])).To);
        async Task OutAsync()
        {
            var thief = new Browser(foyer);
            var (status, says) = await TryAsync(thief, phone);
            Assert.Equal(HttpStatusCode.TooManyRequests, status);
            Assert.Contains("Somebody is getting back in to this account", says, StringComparison.Ordinal);
            foreach (var page in new[] { "/account", CodesPages.Codes, AgainPages.Lost, "/people" }) Assert.Equal(SignInPages.SignIn, (await thief.GoAsync(page)).Path);
            var password = await PasswordAsync(new Browser(foyer), "alex", Sentence);
            Assert.Equal(HttpStatusCode.TooManyRequests, password.Status);
            Assert.Contains("Somebody is getting back in to this account", password.Body, StringComparison.Ordinal);
        }

        await OutAsync();
        var made = await NewWayAsync(back);
        await OutAsync();
        var codes = await WriteDownAsync(back, "/");
        await OutAsync();
        // What they made in it opens it elsewhere too, and goes on where they were.
        var second = new Browser(foyer);
        Assert.Equal(AgainPages.Lost, (await SignInAsync(second, made, "/account")).Path);
        Assert.Equal(AgainPages.Lost, (await PostAsync(back, AgainPages.Lost + "/remove", TokenIn((await back.GoAsync(AgainPages.Lost)).Body), ("id", IdOf(phone)))).To);
        Assert.Equal("/", (await PostAsync(back, AgainPages.Lost, TokenIn((await back.GoAsync(AgainPages.Lost)).Body), ("others", "1"))).To);
        Assert.Equal("/account", (await back.GoAsync("/account")).Path);
        Assert.Equal((10L, 1L, 0L), (await CodesLeftAsync(foyer), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passwords_aside")));
        Assert.Equal(SignInPages.Password + "?wrong=1", (await PasswordAsync(new Browser(foyer), "alex", Sentence)).To?.Split('&')[0]);
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(new Browser(foyer), "alex", paper[1])).To);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(new Browser(foyer), "alex", codes[0])).To);
    }

    /// <summary>They've found their other passkey after all, in the browser the code was typed in.</summary>
    [Fact]
    public async Task A_passkey_found_while_getting_back_in_goes_on_with_it()
    {
        var (foyer, _, phone, paper, _) = await WithPaperAsync(services);
        await using var foyers = foyer;
        var back = await OnAPhoneAsync(foyer);
        await RecoverAsync(back, "alex", paper[0]);
        Assert.Equal(HttpStatusCode.Redirect, (await TryAsync(back, phone)).Status);
        Assert.Equal(CodesPages.Codes, (await back.GoAsync("/account")).Path);
    }

    /// <summary>Whoever stole the paper holds nobody out: in half an hour it's all as it was, what they made is gone, and there's as long again before a code from it works.</summary>
    [Theory]
    [InlineData("session")]
    [InlineData("passkey")]
    [InlineData("password")]
    public async Task What_nobody_finishes_never_was(string by)
    {
        var (foyer, browser, phone, paper, app) = await WithPaperAsync(services);
        await using var foyers = foyer;
        var thief = await OnAPhoneAsync(foyer);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(thief, "alex", paper[0])).To);
        // Another code makes it no longer, and what the first made is gone.
        var early = await NewWayAsync(thief);
        await AgoAsync(foyer, 20);
        thief = await OnAPhoneAsync(foyer);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(thief, "alex", paper[1])).To);
        Assert.Equal(1L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"));
        var made = await NewWayAsync(thief);
        var theirs = await WriteDownAsync(thief, "/");
        await AgoAsync(foyer, 11);

        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync(AgainPages.Lost)).Path);
        var owner = browser;
        if (by == "passkey") owner = await OnAPhoneAsync(foyer, phone);
        if (by == "password")
        {
            owner = new Browser(foyer);
            Assert.Equal(SignInPages.Numbers, (await PasswordAsync(owner, "alex", Sentence)).To?.Split('?')[0]);
            Assert.Equal(HttpStatusCode.Redirect, (await NumbersAsync(owner, app.Next(), "/account")).Status);
        }

        var account = await owner.GoAsync("/account");
        Assert.Equal("/account", account.Path);
        Assert.Contains("Somebody used one of your recovery codes", account.Body, StringComparison.Ordinal);
        Assert.Contains("Your password", account.Body, StringComparison.Ordinal);
        Assert.Equal((8L, 1L, 0L), (await CodesLeftAsync(foyer), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passkeys"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.passwords_aside")));
        foreach (var gone in new[] { early, made }) Assert.NotEqual("/account", (await TryAsync(new Browser(foyer), gone)).Body);
        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync("/account")).Path);
        Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(new Browser(foyer), "alex", theirs[0])).To);
        // And again at once it isn't. It's not used up by that.
        var again = await RecoverAsync(new Browser(foyer), "alex", paper[2]);
        Assert.Equal((HttpStatusCode.TooManyRequests, 8L), (again.Status, await CodesLeftAsync(foyer)));
        Assert.Equal("/account", (await owner.GoAsync("/account")).Path);
        if (by == "session")
        {
            // With new codes the paper is no good for ever.
            await PaperOfAsync(foyer, owner, phone);
            Assert.DoesNotContain("Somebody used one of your recovery codes", (await owner.GoAsync("/account")).Body, StringComparison.Ordinal);
            Assert.Equal(SignInPages.Code + "?wrong=1", (await RecoverAsync(new Browser(foyer), "alex", paper[2])).To);
            return;
        }

        await AgoAsync(foyer, 31);
        Assert.Equal(AgainPages.Again, (await RecoverAsync(new Browser(foyer), "alex", paper[2])).To);
    }

    /// <summary>A session that's ended from the list may have been a thief's, who made an invitation in it.</summary>
    [Fact]
    public async Task An_invitation_goes_with_the_place_it_was_made_in()
    {
        await using var foyer = await LettingInAsync(services);
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var (thief, browser) = (await OnAPhoneAsync(foyer, phone), await OnAPhoneAsync(foyer, phone));
        await InviteAsync(thief, phone, await PersonAsync(foyer, "Sam"));
        var list = (await browser.GoAsync(AccountPages.SignedIn)).Body;
        await PostAsync(browser, AccountPages.SignedIn + "/end", TokenIn(list), ("id", Regex.Match(list, "name=\"id\" value=\"([^\"]+)\"").Groups[1].Value));
        Assert.Equal(SignInPages.SignIn, (await thief.GoAsync("/account")).Path);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes"));
    }

    /// <summary>The invitation was used, and the place not taken yet, when whoever made it is put out: then it isn't taken.</summary>
    [Fact]
    public async Task Whoever_waits_for_a_place_goes_with_the_invitation()
    {
        await using var foyer = await LettingInAsync(services);
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        var sam = await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var browser = await OnAPhoneAsync(foyer, phone);
        var second = await AddWayAsync(browser, phone, TokenIn((await browser.GoAsync(AccountPages.Add)).Body));
        var code = await InviteAsync(browser, phone, await PersonAsync(foyer, "Sam"));
        var fresh = new Browser(foyer);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code));
        await RunAsync(foyer.Database, HomeSavesNothing);
        Assert.Equal(CodesPages.Codes, (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", new MadeUpAuthenticator("foyer.home.example").Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public)))).To);
        await TakeAwayAsync("passkey", foyer, browser, phone, IdOf(second), null);
        await RunAsync(foyer.Database, "DROP TRIGGER no ON home.sign_ins");
        Assert.Equal(SignInPages.SignIn, (await fresh.GoAsync("/account")).Path);
        Assert.Equal((sam.Subject, 2L), (await AskAsync<string>(foyer.Database, "SELECT subject FROM home.people WHERE name = 'Sam'"), await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.accounts")));
    }

    /// <summary>What the home would refuse is said to the adult, and uses nothing up.</summary>
    [Fact]
    public async Task An_invitation_the_home_refuses_isnt_used_up()
    {
        await using var foyer = await LettingInAsync(services);
        var phone = await PasskeyOfAsync(foyer, await AddAsync(foyer, "Alex", MembershipEntity.Adult, "alex"));
        await AddAsync(foyer, "Sam", MembershipEntity.Adult, "sam");
        var browser = await OnAPhoneAsync(foyer, phone);
        var person = await PersonAsync(foyer, "Sam");
        var code = await InviteAsync(browser, phone, person);
        var fresh = new Browser(foyer);
        var token = TokenIn((await fresh.GoAsync(InvitationPages.Invitation)).Body);
        Assert.Equal(InvitationPages.Passkey, (await PostAsync(fresh, InvitationPages.Invitation, token, ("code", code))).To);
        // Meanwhile a part is only for those let in, and Sam is the only one.
        await RunAsync(foyer.Database, $"UPDATE home.parts SET let_in_only = true WHERE id = 'alpha'; INSERT INTO home.person_access (person_id, what, allowed, updated_at) VALUES ('{person}', 'alpha', true, now())");
        var made = new MadeUpAuthenticator("foyer.home.example");
        async Task<string?> UseAsync() => (await PostAsync(fresh, InvitationPages.Passkey, token, ("answer", made.Make((await PostAsync(fresh, InvitationPages.Ask, token)).Body, Public)))).To;
        Assert.Equal(InvitationPages.Passkey + "?wrong=1", await UseAsync());
        Assert.Contains("Only an adult who's in", WebUtility.HtmlDecode((await browser.GoAsync($"{InvitationPages.LetIn}/{person}")).Body), StringComparison.Ordinal);
        Assert.Equal(0L, await AskAsync<long>(foyer.Database, "SELECT count(*) FROM accounts.one_time_codes WHERE used_at IS NOT NULL"));
        await RunAsync(foyer.Database, "UPDATE home.parts SET let_in_only = false WHERE id = 'alpha'");
        Assert.Equal(CodesPages.Codes, await UseAsync());
    }

    /// <summary>Ten minutes after they signed in with it, somebody whose password was stolen is asked who they are, and can answer with their passkey.</summary>
    [Fact]
    public async Task Somebody_with_a_stolen_password_can_still_show_its_them()
    {
        var (foyer, _, phone, _, app) = await WithPaperAsync(services);
        await using var foyers = foyer;
        await RunAsync(foyer.Database, $"UPDATE accounts.accounts SET password_says = {(short)PasswordSays.Stolen}");
        var browser = new Browser(foyer);
        await PasswordAsync(browser, "alex", Sentence);
        await NumbersAsync(browser, app.Next(), "/account");
        await RunAsync(foyer.Database, "UPDATE accounts.sessions SET proved_at = proved_at - interval '11 minutes'");
        var page = await browser.GoAsync(AccountPages.ChangePassword);
        Assert.Contains("Is it still you", page.Body, StringComparison.Ordinal);
        Assert.Equal(AccountPages.NewPassword, (await PostAsync(browser, AccountPages.ChangePassword, TokenIn(page.Body), ("answer", await StillAsync(browser, phone, TokenIn(page.Body), AccountPages.Changing)))).To);
    }
}
