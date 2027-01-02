using System.Security.Claims;
using Mise.Contracts.Household.V1;
using Mise.Server.Auth;
using Mise.Server.Household;

namespace Mise.UnitTests.Household;

public class PersonClaimsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Fact]
    public void The_first_name_comes_from_given_name_then_name_then_username()
    {
        Assert.Equal("Ella", PersonClaims.Read(User(("sub", "s1"), ("given_name", "Ella"), ("name", "Gabriella Smith")))!.FirstName);
        Assert.Equal("Ella", PersonClaims.Read(User(("sub", "s1"), ("name", "Ella Smith")))!.FirstName);
        Assert.Equal("kid-ella", PersonClaims.Read(User(("sub", "s1"), ("preferred_username", "kid-ella")))!.FirstName);
    }

    [Fact]
    public void The_display_name_is_the_full_name()
    {
        var signIn = PersonClaims.Read(User(("sub", "s1"), ("name", "Ella Smith"), (MiseRoles.ClaimType, MiseRoles.Child)))!;

        Assert.Equal(new SignIn("s1", "Ella Smith", "Ella", HouseholdRole.Child), signIn);
    }

    [Fact]
    public void Parent_role_wins_when_both_are_present()
    {
        Assert.Equal(HouseholdRole.Parent,
            PersonClaims.Read(User(("sub", "s1"), ("name", "Dad"), (MiseRoles.ClaimType, MiseRoles.Child), (MiseRoles.ClaimType, MiseRoles.Parent)))!.Role);
        Assert.Equal(HouseholdRole.Child, PersonClaims.Read(User(("sub", "s1"), ("name", "Sam"), (MiseRoles.ClaimType, MiseRoles.Child)))!.Role);
    }

    [Fact]
    public void A_sign_in_without_a_subject_reads_as_null()
    {
        Assert.Null(PersonClaims.Read(User(("name", "Ella"))));
        Assert.Equal("s2", PersonClaims.Read(User((ClaimTypes.NameIdentifier, "s2"), ("name", "Ella")))!.Subject);
    }

    [Fact]
    public void A_clashing_new_name_gets_a_number()
    {
        Assert.Equal("Sam 3", PersonClaims.NewName("Sam", new HashSet<string> { "sam", "sam 2" }));
        Assert.Equal("Sam", PersonClaims.NewName("Sam", new HashSet<string> { "ella" }));
    }

    [Fact]
    public void A_new_person_has_the_whole_name_foyer_gave()
    {
        Assert.Equal("Alex 2", PersonClaims.NewName(" Alex  2 ", new HashSet<string> { "alex" }));
        Assert.Equal("Alex 2 2", PersonClaims.NewName("Alex 2", new HashSet<string> { "alex", "alex 2" }));
        Assert.Equal("Someone", PersonClaims.NewName(" ", new HashSet<string>()));
    }

    [Fact]
    public void A_long_new_name_is_cut_to_fit() =>
        Assert.Equal(PeopleRules.NameMax, PersonClaims.NewName(new string('a', 60), new HashSet<string> { new string('a', 40) }).Length);

    [Fact]
    public void The_first_word_is_split_on_any_whitespace() => Assert.Equal("Ella", PersonClaims.FirstWord("  Ella\tSmith "));
}
