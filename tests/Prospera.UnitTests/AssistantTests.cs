using Prospera.Server.Mcp;

namespace Prospera.UnitTests;

public class AssistantTests
{
    [Fact]
    public void A_name_goes_out_on_one_line_without_hidden_characters_and_is_cut()
    {
        Assert.Equal("Rent and power", Said.Name("Rent\u200b and\u202e\n power\0"));
        Assert.Equal(new string('a', 100), Said.Name(new string('a', 101)));
        // A character of two halves is never cut in two.
        Assert.Equal(new string('a', 99), Said.Name(new string('a', 99) + "\U0001F697"));
        Assert.Equal(new string('a', 98) + "\U0001F697", Said.Name(new string('a', 98) + "\U0001F697z"));
    }

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(123_450, "$1,234.50")]
    [InlineData(-4_505, "-$45.05")]
    public void Money_is_plain_text_and_cents(long cents, string text) => Assert.Equal(new Money(text, cents), Said.Money(cents));

    [Fact]
    public void Percentages_and_kinds_are_words()
    {
        Assert.Equal(("6.25%", "33.33%", "-0.5%"), (Said.Percent(625), Said.Percent(3_333), Said.Percent(-50)));
        Assert.Equal("loan not cleared", Said.Words(Prospera.Contracts.V1.ForecastWarningKind.LoanNotCleared));
    }
}
