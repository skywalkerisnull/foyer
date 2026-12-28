using System.Security.Claims;

namespace Foyer.UnitTests;

/// <summary>The design's "When a part is off or missing" table, row by row.</summary>
public class PartRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 6, 0, 0, TimeSpan.Zero);
    private static readonly ClaimsPrincipal Adult = Who(Roles.Adult), Child = Who(Roles.Child), Nobody = new(new ClaimsIdentity([], "test"));

    private static ClaimsPrincipal Who(string role) => new(new ClaimsIdentity([new Claim(Roles.ClaimType, role)], "test"));
    private static PartStatus Part(bool on = true, bool adultsOnly = false, double? secondsAgo = 1) =>
        new("beta", on, adultsOnly, secondsAgo is { } s ? Now.AddSeconds(-s) : null, new HashSet<string> { "costs.v1" });

    [Fact] public void Running_and_open_is_ready() => Assert.Equal(PartState.Ready, PartRules.For(Part(), Child, Now, "costs.v1"));
    [Fact] public void Off_is_hidden_even_from_an_adult() => Assert.Equal(PartState.Hidden, PartRules.For(Part(on: false), Adult, Now));
    [Fact] public void Never_installed_is_hidden() => Assert.Equal(PartState.Hidden, PartRules.For(null, Adult, Now));
    [Fact] public void Off_and_stopped_is_hidden_not_unavailable() => Assert.Equal(PartState.Hidden, PartRules.For(Part(on: false, secondsAgo: null), Adult, Now));

    [Fact]
    public void Adults_only_is_hidden_from_a_child_whatever_its_state()
    {
        Assert.Equal(PartState.Hidden, PartRules.For(Part(adultsOnly: true), Child, Now));
        Assert.Equal(PartState.Hidden, PartRules.For(Part(adultsOnly: true, secondsAgo: null), Child, Now));
        Assert.Equal(PartState.Ready, PartRules.For(Part(adultsOnly: true), Adult, Now));
    }

    [Theory]
    [InlineData(true, false, null, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, true)] // One child let into an adults' part.
    [InlineData(true, true, null, false)]
    [InlineData(false, true, null, true)]
    [InlineData(false, true, false, false)]
    public void What_an_adult_says_of_someone_opens_or_closes_a_part_to_them(bool child, bool adultsOnly, bool? said, bool open) =>
        Assert.Equal(open ? PartState.Ready : PartState.Hidden, PartRules.For(Part(adultsOnly: adultsOnly), child ? Child : Adult, Now, said: said is { } s ? new Dictionary<string, bool> { [Part().Id] = s } : null));

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void A_closed_part_is_for_those_let_in_and_no_other_adult(bool? said, bool open) =>
        Assert.Equal(open ? PartState.Ready : PartState.Hidden, PartRules.For(Part(adultsOnly: true) with { LetInOnly = true }, Adult, Now, said: said is { } s ? new Dictionary<string, bool> { ["beta"] = s } : null));

    [Theory]
    [InlineData(true, null, false)] // An adult too, until one of them says so.
    [InlineData(true, true, true)]
    [InlineData(false, null, false)]
    [InlineData(false, true, true)]
    public void What_starts_off_is_only_for_whoever_is_given_it(bool adult, bool? said, bool has) =>
        Assert.Equal(has, PartRules.Has(new("beta.wipe", "Wipe it", "For good.", StartsOff: true), adult, said is { } s ? new Dictionary<string, bool> { ["beta.wipe"] = s } : null));

    [Fact] public void Someone_with_no_role_sees_nothing() => Assert.Equal(PartState.Hidden, PartRules.For(Part(), Nobody, Now));

    [Theory]
    [InlineData(14.0, PartState.Ready)]
    [InlineData(16.0, PartState.NotAnswering)]
    [InlineData(null, PartState.NotAnswering)]
    public void Silence_is_not_answering(double? secondsAgo, PartState expected) => Assert.Equal(expected, PartRules.For(Part(secondsAgo: secondsAgo), Adult, Now));

    [Fact] public void Too_old_for_the_link_hides_the_link_but_not_the_part()
    {
        Assert.Equal(PartState.Hidden, PartRules.For(Part(), Adult, Now, "costs.v2"));
        Assert.Equal(PartState.Ready, PartRules.For(Part(), Adult, Now));
    }
}
