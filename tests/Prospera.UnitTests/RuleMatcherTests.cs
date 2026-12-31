using Prospera.Server.Categories;
using Prospera.Server.Data;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class RuleMatcherTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Fuel = Guid.NewGuid();

    private static Rule For(string text, Guid category, Guid? account = null) => new(MatchText.From(text), account, category);

    private static Guid? Match(string description, params Rule[] rules) => RuleMatcher.Match(MatchText.From(description), Account, -10_00, rules);

    [Fact]
    public void The_first_rule_that_matches_wins()
    {
        Assert.Equal(Fuel, Match("CORNER STORE FUEL", For("fuel", Fuel), For("corner store", Groceries)));
        Assert.Equal(Groceries, Match("CORNER STORE FUEL", For("corner store", Groceries), For("fuel", Fuel)));
    }

    [Theory]
    [InlineData(10_00, true)]
    [InlineData(-10_00, false)]
    [InlineData(0, false)]
    public void A_rule_for_money_back_is_only_for_money_in(long cents, bool isBack)
    {
        Rule[] rules = [For("corner", Fuel) with { MoneyBack = MoneyBackKind.Rebate }, For("corner", Groceries)];
        var found = RuleMatcher.First(MatchText.From("Corner store"), Account, cents, rules)!;
        Assert.Equal(isBack ? (Fuel, MoneyBackKind.Rebate) : (Groceries, MoneyBackKind.None), (found.CategoryId, found.MoneyBack));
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
