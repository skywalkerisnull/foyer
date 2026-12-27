using System.Security.Claims;
using Prospera.Server.Auth;

namespace Prospera.UnitTests;

public class AuthTests
{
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
        Assert.Equal(expected, AssistantAuth.HasScope(User([.. scp.Select(s => ("scp", s))]), "access_as_user"));
}
