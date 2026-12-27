using Prospera.Server.Categories;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class RuleMatcherTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Fuel = Guid.NewGuid();

    private static Rule For(string text, Guid category, Guid? account = null) => new(MatchText.From(text), account, category);

    private static Guid? Match(string description, params Rule[] rules) => RuleMatcher.Match(MatchText.From(description), Account, rules);

    [Fact]
    public void The_first_rule_that_matches_wins()
    {
        Assert.Equal(Fuel, Match("CORNER STORE FUEL", For("fuel", Fuel), For("corner store", Groceries)));
        Assert.Equal(Groceries, Match("CORNER STORE FUEL", For("corner store", Groceries), For("fuel", Fuel)));
    }

    [Fact]
    public void A_rule_for_one_account_ignores_others()
    {
        Assert.Equal(Fuel, Match("Corner store", For("corner", Groceries, Guid.NewGuid()), For("corner", Fuel, Account)));
        Assert.Null(Match("Corner store", For("corner", Groceries, Guid.NewGuid())));
    }

    [Theory]
    [InlineData("corner   store")]
    [InlineData(" Corner\tStore ")]
    [InlineData("CORNER STORE")]
    public void Case_and_repeated_spaces_make_no_difference(string text) =>
        Assert.Equal(Groceries, Match("the  corner Store 42", For(text, Groceries)));

    [Fact]
    public void No_match_gives_nothing()
    {
        Assert.Null(Match("Corner store", For("cornerstore", Groceries)));
        Assert.Null(Match("Corner store"));
    }
}
