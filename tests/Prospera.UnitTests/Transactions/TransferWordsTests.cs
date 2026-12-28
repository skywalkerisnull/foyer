using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Transactions;

public sealed class TransferWordsTests
{
    private static readonly Guid Pay = Guid.NewGuid();

    [Fact]
    public void Where_the_money_went_stays_and_a_reference_goes()
    {
        var words = Of([.. Enumerable.Range(0, 12).Select(i => $"TRANSFER {4821 + i * 37} TO 3333"), "TRANSFER 9911 TO 8001"]);
        Assert.Equal("TRANSFER # TO 3333", words("TRANSFER 4821 TO 3333"));
        Assert.Equal("TRANSFER # TO 8001", words("TRANSFER 9911 TO 8001"));
    }

    [Theory]
    [InlineData("TRANSFER TO XX3333 NETBANK")]
    [InlineData("TRANSFER TO *3333")]
    [InlineData("TRANSFER TO ...3333")]
    public void A_masked_number_always_stays(string text)
    {
        var words = Of([.. Enumerable.Range(0, 20).Select(i => text.Replace("3333", $"{1000 + i}", StringComparison.Ordinal)), text]);
        Assert.Equal(text, words(text));
    }

    [Fact]
    public void A_few_are_not_enough_to_call_a_number_a_reference() => Assert.Equal("TO 1001", Of(["TO 1001", "TO 1002", "TO 1003", "TO 1004"])("TO 1001"));

    [Fact]
    public void A_number_that_comes_again_stays_among_references()
    {
        var words = Of([.. Enumerable.Range(0, 40).Select(i => $"TO {5000 + i}"), "TO 8001", "TO 8001"]);
        Assert.Equal(("TO #", "TO 8001"), (words("TO 5001"), words("TO 8001")));
    }

    [Fact]
    public void Only_references_say_nothing() => Assert.Equal("", Of([.. Enumerable.Range(0, 9).Select(i => $"{5000 + i} {700 + i}")])("5001 701"));

    [Theory]
    [InlineData("RENT 25/12/2026")]
    [InlineData("RENT 25 DEC")]
    [InlineData("RENT 25DEC26")]
    [InlineData("RENT 25 DECEMBER 2026")]
    [InlineData("RENT 2026-12-25 08:15")]
    public void A_date_says_nothing(string text) => Assert.Equal("RENT", Of([text])(text));

    [Theory]
    [InlineData("TRANSFER 12 JANE")]
    [InlineData("TRANSFER 12 MARK")]
    [InlineData("TRANSFER 12 DECLAN")]
    [InlineData("RENT 3/14 SMITH ST")]
    [InlineData("RENT 3/12/9 SMITH ST")]
    [InlineData("PAY 45/12/2026")]
    [InlineData("PAY 29:75")]
    public void What_only_looks_like_a_date_stays(string text) => Assert.Equal(text, Of([text])(text));

    private static Func<string, string> Of(IReadOnlyList<string> texts)
    {
        var words = new TransferWords(texts.CountBy(t => t).Select(t => (Pay, false, t.Key, t.Value)));
        return text => words.Of(Pay, false, text);
    }
}
