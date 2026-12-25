using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server.Auth;

namespace Prospera.UnitTests;

public class AuthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Fact]
    public void The_subject_is_oid_when_present_otherwise_sub()
    {
        Assert.Equal(new SignIn("https://issuer", "the-oid", "Alex"), SignIn.From(User(("iss", "https://issuer"), ("sub", "the-sub"), ("oid", "the-oid"), ("name", " Alex "))));
        Assert.Equal(new SignIn("https://issuer", "the-sub", ""), SignIn.From(User(("iss", "https://issuer"), ("sub", "the-sub"))));
    }

    [Fact]
    public void A_token_without_an_issuer_or_subject_is_nobody()
    {
        Assert.Null(SignIn.From(User(("sub", "the-sub"))));
        Assert.Null(SignIn.From(User(("iss", "https://issuer"), ("oid", " "))));
    }

    [Theory]
    [InlineData(true, "access_as_user")]
    [InlineData(true, "other access_as_user")]
    [InlineData(true, "other", "access_as_user")]
    [InlineData(false)]
    [InlineData(false, "")]
    [InlineData(false, "access_as_user_too Access_As_User")]
    public void A_scope_is_one_of_those_the_token_has(bool expected, params string[] scp) =>
        Assert.Equal(expected, AuthSetup.HasScope(User([.. scp.Select(s => ("scp", s))]), "access_as_user"));

    [Theory]
    [InlineData(null, null, "Auth:RequiredScope is not configured.")]
    [InlineData(" ", "false", "Auth:RequiredScope is not configured.")]
    [InlineData("access_as_user", "true", "are both set.")]
    [InlineData("access_as_user", null, null)]
    [InlineData("", "true", null)]
    public void It_starts_only_with_a_required_scope_or_the_mock_sign_in(string? scope, string? mock, string? refusal)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = "https://issuer", ["Auth:RequiredScope"] = scope, ["Auth:MockSignIn"] = mock,
        }).Build();

        var failure = Record.Exception(() => new ServiceCollection().AddProsperaAuth(settings));

        if (refusal is null) Assert.Null(failure);
        else Assert.Contains(refusal, Assert.IsType<InvalidOperationException>(failure).Message);
    }

    [Fact]
    public void A_session_ends_with_its_first_token_to_expire()
    {
        Assert.Equal(Now.AddMinutes(50), SessionLifetime.EndsAt(Now, Now.AddHours(1), Now.AddMinutes(50)));
        Assert.Equal(Now.AddHours(1), SessionLifetime.EndsAt(Now, Now.AddHours(1), null));
    }

    [Fact]
    public void A_session_never_lasts_more_than_12_hours()
    {
        Assert.Equal(Now.AddHours(12), SessionLifetime.EndsAt(Now, Now.AddDays(1), Now.AddDays(90)));
        Assert.Equal(Now.AddHours(12), SessionLifetime.EndsAt(Now));
    }
}
