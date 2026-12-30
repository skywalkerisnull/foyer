using System.Net;
using Foyer.Tests;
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
        var cookie = r.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("foyer.auth=", StringComparison.Ordinal));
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

    private static IDataProtector Protector(Arrangement foyer) => foyer.Front.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("foyer.kept-sign-ins.v1");
}
