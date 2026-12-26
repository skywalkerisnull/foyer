using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Imports;

namespace Prospera.UnitTests.Imports;

public class AccountMatcherTests
{
    private static readonly MatchAccount Everyday = new(Guid.NewGuid(), "Everyday", "4821", AccountKind.Transaction, true);
    private static readonly MatchAccount Saver = new(Guid.NewGuid(), "Saver", "1178", AccountKind.Savings, true);
    private static readonly MatchAccount Card = new(Guid.NewGuid(), "Card", "4821", AccountKind.CreditCard, true);
    private static readonly MatchAccount Closed = new(Guid.NewGuid(), "Old", "5530", AccountKind.Transaction, false);
    private static readonly MatchAccount[] All = [Everyday, Saver, Card, Closed];

    private static MatchFile File(string? lastFour, AccountKind? kind = null, string? number = null, string? bsb = null) => new(number, bsb, lastFour, kind, false);

    private static AccountNumberEntity Number(MatchAccount account, string number, string? bsb = null) => new() { AccountId = account.Id, NumberPrint = number, BsbPrint = bsb };

    [Fact]
    public void A_closed_account_with_the_same_ending_means_asking()
    {
        var open = new MatchAccount(Guid.NewGuid(), "New", "5530", AccountKind.Transaction, true);

        var matched = AccountMatcher.Match(File("5530"), [Closed, open], []);

        Assert.Null(matched.AccountId);
        Assert.NotEmpty(matched.Note);
    }

    [Fact]
    public void A_number_confirmed_before_is_certain_whatever_the_digits_say() =>
        Assert.Equal(new Matched(Saver.Id, ImportAccountMatch.Certain), AccountMatcher.Match(File("4821", number: "n"), All, [Number(Saver, "n")]));

    [Fact]
    public void The_same_number_at_another_bsb_is_another_account() =>
        Assert.Null(AccountMatcher.Match(File(null, number: "n", bsb: "a"), All, [Number(Saver, "n", "b")]).AccountId);

    [Fact]
    public void One_open_account_with_the_ending_and_kind_looks_like_it()
    {
        Assert.Equal(new Matched(Everyday.Id, ImportAccountMatch.LooksLike), AccountMatcher.Match(File("4821", AccountKind.Savings), All, []));
        Assert.Equal(new Matched(Card.Id, ImportAccountMatch.LooksLike), AccountMatcher.Match(File("4821", AccountKind.CreditCard), All, []));
    }

    [Fact]
    public void Two_accounts_sharing_an_ending_are_asked_about() => Assert.Null(AccountMatcher.Match(File("4821"), All, []).AccountId);

    [Fact]
    public void A_closed_match_is_asked_about_and_said()
    {
        var matched = AccountMatcher.Match(File("5530"), All, []);

        Assert.Null(matched.AccountId);
        Assert.Contains("Old", matched.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void An_account_known_by_another_number_does_not_look_like_it() =>
        Assert.Null(AccountMatcher.Match(File("1178", number: "new"), All, [Number(Saver, "old")]).AccountId);

    [Fact]
    public void A_different_ending_or_number_is_a_mismatch()
    {
        Assert.Equal("The file says its account ends 9999. Everyday ends 4821.", AccountMatcher.Mismatch(File("9999"), Everyday, []));
        Assert.NotEqual("", AccountMatcher.Mismatch(File("4821", number: "new"), Everyday, [Number(Everyday, "old")]));
        Assert.Equal("", AccountMatcher.Mismatch(File("9999", number: "n"), Everyday, [Number(Everyday, "n")]));
        Assert.Equal("", AccountMatcher.Mismatch(File("9999") with { FromFileName = true }, Everyday, []));
    }
}
