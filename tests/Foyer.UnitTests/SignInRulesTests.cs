using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.UnitTests;

/// <summary>Whose a sign-in is (ADR-0014). The ones that matter most: nobody stops being themselves, and nobody becomes someone else.</summary>
public class SignInRulesTests
{
    private const string Issuer = "https://provider.example/v2.0", Other = "https://other.example/v2.0";
    private static readonly Guid Sam = Guid.NewGuid(), Alex = Guid.NewGuid();

    private static SignIn As(string subject, string? oid = null, string? issuer = Issuer) => new(subject, "Sam", true, issuer, oid);

    private static (SignInAnswer, Guid?) Whose(SignIn signIn, bool someone, params KnownSignIn[] known)
    {
        var (answer, person) = SignInRules.Whose(signIn, known, someone);
        return (answer, person);
    }

    /// <summary>Those on the trial before any of this: their subject is known and nothing else is.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("oid-1")]
    public void Someone_known_by_subject_alone_stays_themselves(string? oid) =>
        Assert.Equal((SignInAnswer.Known, Sam), Whose(As("s1", oid), true, new(Sam, "s1", null, null), new(Alex, "s2", null, null)));

    [Fact]
    public void Known_by_issuer_and_subject_with_or_without_the_lasting_id()
    {
        var sam = new KnownSignIn(Sam, "s1", Issuer, "oid-1");
        Assert.Equal((SignInAnswer.Known, Sam), Whose(As("s1", "oid-1"), true, sam));
        Assert.Equal((SignInAnswer.Known, Sam), Whose(As("s1"), true, sam));
        Assert.Equal((SignInAnswer.Known, Sam), Whose(As("s1", "oid-1"), true, sam with { ObjectId = null }));
    }

    [Fact]
    public void Foyer_registered_afresh_gives_another_subject_and_the_lasting_id_still_finds_them() =>
        Assert.Equal((SignInAnswer.Moved, Sam), Whose(As("new", "oid-1"), true, new(Sam, "s1", Issuer, "oid-1"), new(Alex, "s2", Issuer, "oid-2")));

    [Fact]
    public void The_lasting_id_counts_only_from_the_same_provider() =>
        Assert.Equal((SignInAnswer.New, (Guid?)null), Whose(As("new", "oid-1", Other), false, new KnownSignIn(Sam, "s1", Issuer, "oid-1")));

    /// <summary>The rest of Foyer finds people by subject. So one that is somebody's, but not this somebody's, gets nowhere at all.</summary>
    [Fact]
    public void Another_persons_subject_from_elsewhere_or_with_another_id_is_refused()
    {
        var sam = new KnownSignIn(Sam, "s1", Issuer, "oid-1");
        Assert.Equal((SignInAnswer.Refused, (Guid?)null), Whose(As("s1", "oid-1", Other), true, sam));
        Assert.Equal((SignInAnswer.Refused, (Guid?)null), Whose(As("s1", "oid-9"), true, sam));
        // Even when its lasting id is a third person's.
        Assert.Equal((SignInAnswer.Refused, (Guid?)null), Whose(As("s1", "oid-2"), true, sam, new(Alex, "s2", Issuer, "oid-2")));
    }

    [Fact]
    public void Not_known_they_are_asked_when_it_could_be_someone_and_are_new_when_it_couldnt()
    {
        var alex = new KnownSignIn(Alex, "s2", Issuer, "oid-2");
        Assert.Equal((SignInAnswer.Asks, (Guid?)null), Whose(As("new", "oid-9"), true, alex));
        Assert.Equal((SignInAnswer.New, (Guid?)null), Whose(As("new", "oid-9"), false, alex));
    }

    [Theory]
    [InlineData(null, false, 1, true, true)]
    [InlineData("s1", false, 1, true, false)]
    [InlineData(null, true, 1, true, false)]
    [InlineData(null, false, 2, true, false)]
    [InlineData(null, false, 2, false, true)]
    public void It_could_be_someone_of_the_same_kind_without_a_sign_in_who_may_ever_have_one(string? subject, bool never, int role, bool adult, bool could) =>
        Assert.Equal(could, SignInRules.CouldBe(new PersonEntity { Name = "Sam", NameKey = "sam", Subject = subject, NeverSignsIn = never, Role = (short)role }, adult));

    /// <summary>Taking somebody's place on one's own word is the same whether at first sign-in or by moving one's own later.</summary>
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    public void Moving_ones_own_to_somebody_here_waits_for_another_adult(bool own, bool toSomeoneHere, bool named, bool waits) =>
        Assert.Equal(waits, SignInRules.WaitsForAnother(own, toSomeoneHere, named));

    [Theory]
    // One who's confirmed speaks for others; never for themselves, even alone: the others may have been removed to get there.
    [InlineData(false, false, false, true, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, false, true, false)]
    // One who isn't speaks for nobody while somebody else can, and for others when nobody can: so the only adult isn't stuck.
    [InlineData(false, true, false, true, false)]
    [InlineData(false, true, false, false, true)]
    // One the server's settings name always may.
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, true)]
    public void Who_may_say_who_someone_is(bool own, bool unconfirmed, bool named, bool anotherCan, bool may) =>
        Assert.Equal(may, SignInRules.MaySay(own, unconfirmed, named, anotherCan));

    /// <summary>A new table of <c>home</c> about a person must say which it is, or one person's private things could be left for the next.</summary>
    [Fact]
    public void Everything_of_a_persons_either_goes_with_their_sign_in_or_stays()
    {
        using var db = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql("Host=nowhere").Options);
        var theirs = db.Model.GetEntityTypes().Where(t => t.GetForeignKeys().Any(k => k.PrincipalEntityType.ClrType == typeof(PersonEntity) && k.DeleteBehavior == DeleteBehavior.Cascade)).Select(t => t.ClrType.Name).Order();
        Assert.Equal(theirs, SignIns.GoWithIt.Concat(SignIns.StayWithThePerson).Concat(SignIns.GoAsSettings).Select(t => t.Name).Order());
        Assert.Empty(SignIns.GoWithIt.Intersect(SignIns.StayWithThePerson).Concat(SignIns.GoAsSettings.Intersect(SignIns.GoWithIt.Concat(SignIns.StayWithThePerson))));
    }
}
