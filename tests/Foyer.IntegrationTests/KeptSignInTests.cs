using System.Net;
using Foyer.Tests;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Staying signed in (ADR-0020). The provider is asked again after a second and a half here, not an hour.</summary>
public sealed class KeptSignInTests(Services services)
{
    private const string Often = "--Auth:AskedAgainAfter=00:00:02";
    private static readonly TimeSpan Past = TimeSpan.FromSeconds(2.2);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<bool> Both => [false, true];

    private static async Task<object?> AskAsync(Arrangement foyer, string sql)
    {
        await using var c = new NpgsqlConnection(foyer.Database);
        await c.OpenAsync(Ct);
        await using var ask = new NpgsqlCommand(sql, c);
        return await ask.ExecuteScalarAsync(Ct);
    }

    private static async Task<bool> IsInAsync(HttpClient who, string path = "/")
    {
        using var r = await who.GetAsync(path, Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK || r.Headers.Location!.AbsolutePath.EndsWith("/authorize", StringComparison.Ordinal), $"{path}: {(int)r.StatusCode}");
        return r.StatusCode == HttpStatusCode.OK;
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Someone_stays_signed_in_when_the_providers_tokens_have_ended(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, $"--Auth:Authority={services.ShortIssuer}");
        var alex = await foyer.SignInAsync("alex");
        await Task.Delay(TimeSpan.FromSeconds(9), Ct);
        // A page asks for many things at once, all with the old cookie, of the front and of a part.
        var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => IsInAsync(alex, i % 2 == 0 ? "/attention" : "/alpha/plan")));
        Assert.All(all, Assert.True);
        Assert.Equal(1L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins WHERE used_at > started_at + interval '5 seconds'"));
        Assert.True(await IsInAsync(alex));
    }

    [Fact]
    public async Task The_browser_keeps_it_when_closed_and_is_never_given_what_renews_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Often);
        var alex = await foyer.SignInAsync("alex");
        await Task.Delay(Past, Ct);
        using var r = await alex.GetAsync("/", Ct);
        var cookie = r.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("__Host-foyer.session=", StringComparison.Ordinal));
        var expires = DateTimeOffset.Parse(cookie.Split("expires=")[1].Split(';')[0], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromDays(29.9), TimeSpan.FromDays(30.1));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        var kept = (string)(await AskAsync(foyer, "SELECT tokens FROM home.kept_sign_ins"))!;
        Assert.DoesNotContain("Refresh", kept);
        Assert.Contains("\"Refresh\":\"", Protector(foyer).Unprotect(kept));
    }

    [Theory]
    [InlineData(29, 170, null, null, true)]
    [InlineData(31, 31, null, null, false)]
    [InlineData(0, 181, null, null, false)]
    [InlineData(31, 31, 40, null, true)]
    [InlineData(11, 11, 10, null, false)]
    [InlineData(0, 21, null, 20, false)]
    [Setting("home.signed_in_idle"), Setting("home.signed_in_most")]
    public async Task It_ends_after_30_days_unused_and_after_180_at_most_unless_said_otherwise(int unused, int ago, int? idle, int? most, bool stays)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, [Often, .. idle is null ? (string[])[] : [$"--Home:SignedInIdle={idle}"], .. most is null ? (string[])[] : [$"--Home:SignedInMost={most}"]]);
        var alex = await foyer.SignInAsync("alex");
        await AskAsync(foyer, $"UPDATE home.kept_sign_ins SET used_at = now() - interval '{unused} days', started_at = now() - interval '{ago} days'");
        await Task.Delay(Past, Ct);
        Assert.Equal(stays, await IsInAsync(alex));
        Assert.Equal(stays ? 1L : 0L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"));
        // Near the most, it ends there and not 30 days on.
        if (stays) Assert.Equal(true, await AskAsync(foyer, $"SELECT ends_at BETWEEN now() + interval '{Math.Min(idle ?? 30, 180 - ago)} days' - interval '1 hour' AND now() + interval '{Math.Min(idle ?? 30, 180 - ago)} days' FROM home.kept_sign_ins"));
    }

    [Fact]
    public async Task Signing_out_ends_it_for_a_copy_of_the_cookie_too_and_for_no_other_browser()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Often);
        var (phone, computer) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("alex"));
        string? cookie = null;
        using (var page = await phone.GetAsync("/", Ct)) cookie = page.RequestMessage!.Headers.GetValues("Cookie").Single();
        var html = await phone.GetStringAsync("/", Ct);
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using (var gone = await phone.PostAsync("/signout", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct)) Assert.Equal(HttpStatusCode.Redirect, gone.StatusCode);
        Assert.Equal(1L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"));
        // An answer that was on its way brings its cookie back to the browser that signed out: it's still out, though the hour isn't over.
        using (var late = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { { "Cookie", cookie } } })
        using (var r = await phone.SendAsync(late, Ct))
        {
            Assert.Contains("foyer.out=", string.Join(' ', late.Headers.GetValues("Cookie")));
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }

        await Task.Delay(Past, Ct);
        using var copy = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = foyer.Address, DefaultRequestHeaders = { { "Cookie", cookie } } };
        Assert.False(await IsInAsync(copy));
        Assert.True(await IsInAsync(computer));
    }

    [Fact]
    public async Task One_the_provider_refuses_is_over()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Often);
        var alex = await foyer.SignInAsync("alex");
        var kept = System.Text.Json.Nodes.JsonNode.Parse(Protector(foyer).Unprotect((string)(await AskAsync(foyer, "SELECT tokens FROM home.kept_sign_ins"))!))!;
        kept["Refresh"] = "taken-back";
        await AskAsync(foyer, $"UPDATE home.kept_sign_ins SET tokens = '{Protector(foyer).Protect(kept.ToJsonString())}'");
        await Task.Delay(Past, Ct);
        Assert.False(await IsInAsync(alex));
    }

    /// <summary>The provider, seen from Foyer: what it's asked, and nothing when it's away.</summary>
    private sealed class Provider() : DelegatingHandler(new SocketsHttpHandler())
    {
        public bool Away { get; set; }
        public System.Collections.Concurrent.ConcurrentQueue<string> Renewals { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Away) throw new HttpRequestException("Away.");
            if (request.Method == HttpMethod.Post && await request.Content!.ReadAsStringAsync(ct) is var asks && asks.Contains("grant_type=refresh_token", StringComparison.Ordinal)) Renewals.Enqueue(asks);
            var answer = await base.SendAsync(request, ct);
            if (!request.RequestUri!.AbsolutePath.EndsWith("openid-configuration", StringComparison.Ordinal)) return answer;
            // As Entra's does.
            var says = System.Text.Json.Nodes.JsonNode.Parse(await answer.Content.ReadAsStringAsync(ct))!;
            says["scopes_supported"] = new System.Text.Json.Nodes.JsonArray("openid", "profile", "offline_access");
            answer.Content = new StringContent(says.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            return answer;
        }
    }

    private Task<Arrangement> WithAsync(Provider provider) => Arrangement.StartAsync(services, split: false, null, null,
        s => s.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o => o.BackchannelHttpHandler = provider), Often);

    [Fact]
    public async Task What_renews_it_is_asked_for_at_the_sign_in_and_each_time()
    {
        var provider = new Provider();
        await using var foyer = await WithAsync(provider);
        using var stranger = foyer.NewBrowser();
        using (var r = await stranger.GetAsync("/", Ct)) Assert.Contains("offline_access", r.Headers.Location!.Query);
        var alex = await foyer.SignInAsync("alex");
        await Task.Delay(Past, Ct);
        Assert.True(await IsInAsync(alex));
        Assert.Contains("offline_access", Assert.Single(provider.Renewals));
    }

    [Fact]
    public async Task While_the_provider_is_away_nobody_gets_in_past_the_hour_and_anyone_can_still_sign_out()
    {
        var provider = new Provider();
        await using var foyer = await WithAsync(provider);
        var alex = await foyer.SignInAsync("alex");
        var token = System.Text.RegularExpressions.Regex.Match(await alex.GetStringAsync("/", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        provider.Away = true;
        await Task.Delay(Past, Ct);
        Assert.False(await IsInAsync(alex));
        // They're still signed in, should it come back.
        Assert.Equal(1L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"));
        using (var gone = await alex.PostAsync("/signout", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct)) Assert.Equal(HttpStatusCode.Redirect, gone.StatusCode);
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"));
    }

    [Fact]
    public async Task Signing_in_again_ends_the_session_that_browser_had()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, Often);
        static async Task<string> CookiesOf(HttpClient browser)
        {
            using var r = await browser.GetAsync("/", Ct);
            return r.RequestMessage!.Headers.GetValues("Cookie").Single();
        }

        var had = await CookiesOf(await foyer.SignInAsync("alex"));
        using var again = foyer.NewBrowser();
        using var challenge = await again.GetAsync("/", Ct);
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var login = await provider.PostAsync(challenge.Headers.Location, new FormUrlEncodedContent([new("username", "alex")]), Ct);
        using var back = new HttpRequestMessage(HttpMethod.Get, login.Headers.Location) { Headers = { { "Cookie", had } } };
        using (var signedIn = await again.SendAsync(back, Ct)) Assert.Contains("__Host-foyer.session=", string.Join(' ', signedIn.Headers.GetValues("Set-Cookie")));
        Assert.Equal(1L, await AskAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"));
    }

    /// <summary>The cookies had other names until 2027. Whoever has those stays who they are, with the page they had open, and has the new ones from then on.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cookie_by_its_old_name_is_taken_and_named_anew(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        string had, token;
        using (var first = await (await foyer.SignInAsync("alex")).GetAsync("/people/new", Ct))
        {
            token = System.Text.RegularExpressions.Regex.Match(await first.Content.ReadAsStringAsync(Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            had = string.Join("; ", [first.RequestMessage!.Headers.GetValues("Cookie").Single(), .. first.Headers.TryGetValues("Set-Cookie", out var set) ? set.Select(c => c.Split(';')[0]) : []]);
        }

        Assert.Contains("__Host-foyer.session", had, StringComparison.Ordinal);
        Assert.Contains("__Host-foyer.af=", had, StringComparison.Ordinal);
        // As it was given before the names were changed: without what's in every one given since.
        var format = foyer.Front.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get("Cookies").TicketDataFormat;
        var planted = had.Replace("__Host-", "", StringComparison.Ordinal);
        var asGiven = System.Text.RegularExpressions.Regex.Match(had, "__Host-foyer\\.session=([^;]+)").Groups[1].Value;
        Assert.DoesNotContain("chunks-", asGiven, StringComparison.Ordinal);
        var ticket = format.Unprotect(asGiven)!;
        Assert.True(ticket.Properties.Items.Remove("foyer.named"));
        var old = planted.Replace(asGiven, format.Protect(ticket), StringComparison.Ordinal);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = foyer.Address };
        async Task<(System.Net.HttpStatusCode Status, string[] Set)> SendAsync(HttpMethod how, string path, string cookies, params (string Key, string Value)[] form)
        {
            using var ask = new HttpRequestMessage(how, path) { Headers = { { "Cookie", cookies } } };
            if (how == HttpMethod.Post) ask.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
            using var got = await http.SendAsync(ask, Ct);
            return (got.StatusCode, got.Headers.TryGetValues("Set-Cookie", out var all) ? [.. all] : []);
        }

        // Whichever page they open first, in whichever container.
        foreach (var page in new[] { "/", "/alpha/plan" })
        {
            var (status, set) = await SendAsync(HttpMethod.Get, page, old);
            Assert.Equal((page, System.Net.HttpStatusCode.OK), (page, status));
            foreach (var name in new[] { "foyer.session", "foyer.af" })
            {
                Assert.Contains(set, c => c.StartsWith("__Host-" + name + "=", StringComparison.Ordinal) && c.Contains("; path=/;", StringComparison.Ordinal) && c.Contains("secure", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.Ordinal) && !c.Contains("domain", StringComparison.Ordinal));
                Assert.Contains(set, c => c.StartsWith(name + "=;", StringComparison.Ordinal) && c.Contains("expires=Thu, 01 Jan 1970", StringComparison.Ordinal));
            }

            // What they're given holds by itself.
            var given = string.Join("; ", set.Select(c => c.Split(';')[0]).Where(c => c.StartsWith("__Host-", StringComparison.Ordinal) && !c.EndsWith('=')));
            var (again, more) = await SendAsync(HttpMethod.Get, page, given);
            Assert.Equal((System.Net.HttpStatusCode.OK, 0), (again, more.Length));
        }

        // The form on the page they had open.
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/signout", old)).Status);
        var (ended, gone) = await SendAsync(HttpMethod.Post, "/signout", old, ("__RequestVerificationToken", token));
        Assert.Equal(System.Net.HttpStatusCode.Redirect, ended);
        Assert.Contains(gone, c => c.StartsWith("foyer.session=;", StringComparison.Ordinal));
        // One that was given by the new name was never kept by the old one: another site beside this one put it there.
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await SendAsync(HttpMethod.Get, "/", planted)).Status);
        // An old one beside a new one may be anybody's.
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await SendAsync(HttpMethod.Get, "/", "__Host-foyer.session=nonsense; " + old)).Status);
    }

    private static IDataProtector Protector(Arrangement foyer) => foyer.Front.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("foyer.kept-sign-ins.v1");
}
