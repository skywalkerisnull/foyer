using System.Security.Claims;
using Foyer.Host.Auth;

namespace Foyer.UnitTests;

public class ApiScopeTests
{
    [Theory]
    [InlineData(true, "scp", "access_as_user")]
    [InlineData(true, "scp", "other access_as_user")]
    [InlineData(true, "scope", "openid api://foyer/access_as_user")]
    [InlineData(false, "scp", "access_as_users")]
    [InlineData(false, "name", "access_as_user")]
    public void Only_a_token_with_foyers_scope_is_for_the_api(bool met, string claim, string value) =>
        Assert.Equal(met, ApiScope.IsMet(new ClaimsPrincipal(new ClaimsIdentity([new Claim(claim, value)])), ["api://foyer/access_as_user"]));

    [Theory]
    [InlineData(true, "azp", "FOYER-web")]
    [InlineData(true, "appid", "foyer-web")]
    [InlineData(false, "azp", "an-assistant")]
    [InlineData(false, "name", "foyer-web")]
    public void Only_a_token_given_to_one_of_foyers_programs_is_for_the_api(bool taken, string claim, string value) =>
        Assert.Equal(taken, ApiScope.IsFrom(new ClaimsPrincipal(new ClaimsIdentity([new Claim(claim, value)])), ["foyer-web"]));

    [Fact]
    public void With_no_scope_set_theres_nothing_to_check() => Assert.True(ApiScope.IsMet(new ClaimsPrincipal(new ClaimsIdentity()), []));
}
