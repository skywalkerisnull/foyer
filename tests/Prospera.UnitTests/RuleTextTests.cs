using Prospera.Server.Categories;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class RuleTextTests
{
    [Theory]
    [InlineData("GUMLEAF GROCERS NEWTOWN 2042", "GUMLEAF GROCERS")]
    [InlineData("Visa Purchase 23/12 Railway  Square Cafe", "RAILWAY SQUARE")]
    [InlineData("FERNDALE 1234 SYDNEY", "FERNDALE")]
    [InlineData("THE OLD MILL BAKERY", "THE OLD MILL BAKERY")]
    [InlineData("7-ELEVEN 2041", "7-ELEVEN")]
    [InlineData("=1+1", "=1+1")]
    [InlineData("PAYMENT 5678", "PAYMENT 5678")]
    public void Suggests_who_was_paid(string description, string expected)
    {
        var text = RuleText.Suggest(description);

        Assert.Equal(expected, text);
        Assert.Contains(text, MatchText.From(description));
    }
}
