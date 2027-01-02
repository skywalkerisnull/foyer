using System.Security.Claims;
using Foyer.Host.Accounts;
using Foyer.Host.Auth;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

/// <summary>Foyer's own provider: when its keys change, who its settings say signs people in, and who runs Foyer then (ADR-0029).</summary>
public sealed class ProviderRulesTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);

    private static IConfiguration With(params (string Key, string? Value)[] said) => new ConfigurationBuilder().AddInMemoryCollection(said.Select(s => KeyValuePair.Create(s.Key, s.Value))).Build();
    private static SigningKeyEntity Key(double usedDaysAgo) => new() { Id = Guid.NewGuid(), Secret = "", MadeAt = Now, UsedFrom = Now.AddDays(-usedDaysAgo) };

    [Fact]
    public void A_key_is_shown_for_a_day_before_it_signs_and_two_weeks_after()
    {
        Assert.Equal(Now, KeyRules.Next([], Now));
        var first = Key(88.9);
        Assert.Null(KeyRules.Next([first], Now));
        first = Key(89);
        Assert.Equal(Now.AddDays(1), KeyRules.Next([first], Now));
        // Made, it's shown and doesn't sign, and there's no third.
        var next = Key(-1);
        Assert.Null(KeyRules.Next([first, next], Now));
        Assert.Same(first, KeyRules.Signs([first, next], Now));
        Assert.Same(next, KeyRules.Signs([first, next], Now.AddDays(1)));
        Assert.Empty(KeyRules.Done([first, next], Now.AddDays(14.9)));
        Assert.Equal([first], KeyRules.Done([first, next], Now.AddDays(15)));
        // A Foyer nobody opened for a year still gives everyone that day.
        Assert.Equal(Now.AddDays(1), KeyRules.Next([Key(365)], Now));
    }

    [Fact]
    public void Another_provider_goes_before_Foyers_own_and_its_settings_stay_as_they_are()
    {
        var entra = FoyerAuthOptions.From(With(("Auth:Authority", "https://login.example/tenant"), ("Auth:ClientId", "entra-client"), ("Auth:Own", "true"), ("Auth:PublicUrl", "https://foyer.home.example"), ("Auth:Scopes:0", "api://foyer/use")));
        Assert.Equal(("https://login.example/tenant", "entra-client", "api://foyer/use"), (entra.Authority, entra.ClientId, entra.Scopes.Single()));
        var own = FoyerAuthOptions.From(With(("Auth:Own", "true"), ("Auth:PublicUrl", "https://foyer.home.example"), ("Auth:ClientId", "left-over"), ("Auth:ClientSecret", "left over"), ("Auth:Audience", "left-over")));
        Assert.Equal(("https://foyer.home.example/", "foyer-web", "foyer-api", "foyer", ""), (own.Authority, own.ClientId, own.Audience, own.Scopes.Single(), own.ClientSecret));
        // With neither there's nobody to sign people in.
        Assert.Equal("", FoyerAuthOptions.From(With()).Authority);
        Assert.Contains("Auth:PublicUrl", Assert.Throws<InvalidOperationException>(() => FoyerAuthOptions.From(With(("Auth:Own", "true")))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_Foyers_own_accounts_only_the_subject_says_who_runs_it()
    {
        static ClaimsPrincipal Who(string subject, string username) => new(new ClaimsIdentity([new("sub", subject), new("preferred_username", username), new("oid", username), new(Roles.ClaimType, Roles.Adult)], "test"));
        foreach (var key in new[] { RunsFoyer.Key, "Home:FirstIn" })
        {
            (string, string?)[] said = [(key, "alex, 3f9a")];
            Assert.True(ServersOwn.Names(With(said), key, Who("else", "alex")));
            var own = With([.. said, ("Auth:Own", "true"), ("Auth:PublicUrl", "https://foyer.home.example")]);
            Assert.False(ServersOwn.Names(own, key, Who("else", "alex")));
            Assert.True(ServersOwn.Names(own, key, Who("3f9a", "sam")));
            Assert.False(ServersOwn.Names(own, key, Who("3F9A", "sam")));
        }
    }

    [Fact]
    public void Foyers_word_for_itself_is_good_for_two_minutes_and_no_other_is()
    {
        var (keys, clock) = (new EphemeralDataProtectionProvider(), new Clock());
        var foyer = new FoyerItself(keys, clock);
        var word = foyer.Word();
        Assert.True(foyer.Is(word));
        Assert.False(new FoyerItself(new EphemeralDataProtectionProvider(), clock).Is(word));
        // What goes with each call between containers is no proof of this.
        Assert.False(foyer.Is(new OwnCall(keys, clock).Word()));
        foreach (var wrong in (string?[])[null, "", "word", new string('a', 600)]) Assert.False(foyer.Is(wrong));
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.False(foyer.Is(word));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = ProviderRulesTests.Now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
