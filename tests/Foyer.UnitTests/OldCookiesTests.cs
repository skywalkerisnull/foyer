using Foyer.Host.Auth;
using Foyer.Host.Parts;

namespace Foyer.Tests;

public class OldCookiesTests
{
    [Theory]
    [InlineData("foyer.session=a=b; foyer.sessionC1=c; x=1; foyer.af=f", true, true, "__Host-foyer.session=a=b; __Host-foyer.sessionC1=c; x=1; __Host-foyer.af=f")]
    [InlineData("foyer.session=a; x=1;foyer.af=f", false, false, "x=1")]
    [InlineData("__Host-foyer.session=new; foyer.session=old; foyer.sessions=mine", false, false, "__Host-foyer.session=new; foyer.sessions=mine")]
    public void The_old_names_are_made_new_or_left_out(string sent, bool session, bool form, string taken) => Assert.Equal(taken, OldCookies.Renamed(sent, session, form));

    [Theory]
    [InlineData(null, "")]
    [InlineData("foyer.theme=dark; a=1", "foyer.theme=dark; a=1")]
    [InlineData("__Host-foyer.session=chunks-2; __Host-foyer.sessionC1=x; __Host-foyer.af=f; __Host-foyer.account=s; a=1; __Host-foyer.device=d; __Host-foyer.codes=c", "__Host-foyer.session=chunks-2; __Host-foyer.sessionC1=x; __Host-foyer.af=f; a=1")]
    [InlineData("__Host-foyer.account=s", "")]
    public void A_part_is_given_the_session_and_its_own(string? sent, string given) => Assert.Equal(given, PartsGateway.ForParts(sent));
}
