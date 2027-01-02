using Foyer.Contracts.Home.V1;
using Foyer.Host.Components;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Google.Protobuf.WellKnownTypes;

namespace Foyer.UnitTests;

/// <summary>What an adult is told of earlier merges as they're asked who someone is (ADR-0014).</summary>
public class MergedBeforeTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

    // The evening of the 27th in London is the 28th here.
    private static MergeNote Note(string name, string by, bool them = false, int year = 2026) =>
        new() { Name = name, Into = "Pat", By = by, ByThem = them, At = new DateTimeOffset(year, 12, 27, 20, 0, 0, TimeSpan.Zero).ToTimestamp() };

    [Fact]
    public void It_says_who_became_whom_who_did_it_and_when() =>
        Assert.Equal(["Sam was made the same person as Pat by Alex on 28 December.", "Saying yes gives them both histories."], MergedBefore.Say([Note("Sam", "Alex")], Brisbane, Now));

    [Fact]
    public void One_who_did_it_themselves_is_said_first_with_the_name_they_had() =>
        Assert.Equal(
            ["Whoever is asking did this themselves: Sam was made the same person as Pat by Pat 2 on 28 December.", "Robin was made the same person as Pat by Alex on 28 December 2025.", "Saying yes gives them all of these histories."],
            MergedBefore.Say([Note("Robin", "Alex", year: 2025), Note("Sam", "Pat 2", them: true)], Brisbane, Now));

    [Fact]
    public void With_none_theres_nothing_to_say() => Assert.Empty(MergedBefore.Say([], Brisbane, Now));

    [Theory]
    // As they were, or since moved to somebody else: the sign-in is what's compared.
    [InlineData("s1", "i", "o1", true)]
    [InlineData("s1", null, null, true)]
    // Foyer registered afresh.
    [InlineData("s9", "i", "o1", true)]
    [InlineData("s9", "i", "o2", false)]
    [InlineData("s9", "elsewhere", "o1", false)]
    [InlineData("s9", null, null, false)]
    [InlineData("s1", "elsewhere", "o1", false)]
    public void Whoever_did_it_is_known_by_their_sign_in(string subject, string? issuer, string? oid, bool same)
    {
        var note = new MergeEntity { BySubject = "s1", ByIssuer = "i", ByObjectId = "o1" };
        Assert.Equal(same, SignInRules.DidIt(note, new SignInEntity { Subject = subject, Issuer = issuer, ObjectId = oid }));
    }
}
