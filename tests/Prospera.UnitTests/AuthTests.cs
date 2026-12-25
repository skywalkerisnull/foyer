using System.Security.Claims;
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
