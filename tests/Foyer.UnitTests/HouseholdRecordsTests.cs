using System.Security.Claims;
using Foyer.Host.Data;
using Foyer.Host.Home;

namespace Foyer.UnitTests;

/// <summary>What's written of a person beside <c>home.people</c>: their place in the household, and the sign-in they're known by.</summary>
public class HouseholdRecordsTests
{
    private const string Issuer = "https://provider.example/v2.0";
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) => new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    private static PersonEntity Sam(string? subject = "sub-1", bool? adult = true, short role = 1) =>
        new() { Id = Guid.CreateVersion7(), Name = "Sam", NameKey = "sam", Role = role, Subject = subject, SignedInAsAdult = adult };

    [Fact]
    public void A_sign_in_says_who_vouches_for_it_and_its_lasting_id()
    {
        var signIn = PeopleRules.Read(User(("iss", Issuer), ("sub", "sub-1"), ("oid", "oid-1"), ("name", "Sam Jones")))!;
        Assert.Equal((Issuer, "sub-1", "oid-1", "Sam"), (signIn.Issuer, signIn.Subject, signIn.ObjectId, signIn.FirstName));
    }

    /// <summary>The session's cookie keeps no "iss" claim, but each claim in it says who issued it.</summary>
    [Fact]
    public void A_session_still_says_who_vouched_for_it()
    {
        var fromCookie = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "sub-1", ClaimValueTypes.String, Issuer)], "cookie"));
        Assert.Equal(Issuer, PeopleRules.Read(fromCookie)!.Issuer);
        var unsaid = PeopleRules.Read(User(("sub", "sub-1")))!;
        Assert.Null(unsaid.Issuer);
        Assert.Null(unsaid.ObjectId);
    }

    /// <summary>The people already here when this arrives: known by their subject alone, with the rest unknown until they next sign in.</summary>
    [Fact]
    public void Someone_already_here_keeps_their_subject_and_the_rest_is_unknown()
    {
        var sam = Sam();
        var signIn = HouseholdRecords.SignInOf(sam, null, null, false, Now)!;
        Assert.Equal((sam.Id, "sub-1", null, null, false), (signIn.PersonId, signIn.Subject, signIn.Issuer, signIn.ObjectId, signIn.Unconfirmed));
        Assert.Null(HouseholdRecords.SignInOf(Sam(null, null), null, null, false, Now));
    }

    [Fact]
    public void The_next_sign_in_fills_in_the_rest_and_never_replaces_it()
    {
        var sam = Sam();
        var kept = HouseholdRecords.SignInOf(sam, null, null, false, Now)!;
        Assert.Same(kept, HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-1", "Sam", true, Issuer, "oid-1"), false, Now.AddDays(1)));
        Assert.Equal((Issuer, "oid-1", Now), (kept.Issuer, kept.ObjectId, kept.LinkedAt));

        HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-1", "Sam", true, "https://other.example", "oid-2"), false, Now);
        Assert.Equal((Issuer, "oid-1"), (kept.Issuer, kept.ObjectId));
        // Said by an app's token without an id, nothing is lost.
        HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-1", "Sam", true, Issuer, null), false, Now);
        Assert.Equal("oid-1", kept.ObjectId);
    }

    [Fact]
    public void An_id_from_another_provider_or_that_is_someone_elses_isnt_written()
    {
        var sam = Sam();
        var kept = new SignInEntity { PersonId = sam.Id, Subject = "sub-1", Issuer = Issuer };
        HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-1", "Sam", true, "https://other.example", "oid-2"), false, Now);
        Assert.Null(kept.ObjectId);
        HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-1", "Sam", true, Issuer, "oid-1"), true, Now);
        Assert.Null(kept.ObjectId);
        // Somebody else's sign-in fills in nothing of Sam's.
        HouseholdRecords.SignInOf(sam, kept, new SignIn("sub-9", "Sam", true, Issuer, "oid-9"), false, Now);
        Assert.Null(kept.ObjectId);
    }

    [Theory]
    [InlineData(null, 1, 1)]
    [InlineData(null, 2, 2)]
    [InlineData(true, 2, 1)]
    [InlineData(false, 1, 2)]
    public void Their_latest_sign_in_says_adult_or_child_and_before_one_their_role_does(bool? adult, int role, int kind) =>
        Assert.Equal(kind, HouseholdRecords.KindOf(Sam(adult: adult, role: (short)role)));

    [Theory]
    [InlineData(0, true)]
    [InlineData(1899, false)]
    [InlineData(1900, true)]
    [InlineData(2026, true)]
    [InlineData(2027, false)]
    [InlineData(-1, false)]
    public void A_birth_year_is_a_year_someone_here_could_be_born_in(int year, bool fine) => Assert.Equal(fine, PeopleRules.IsBirthYear(year, 2026));
}
