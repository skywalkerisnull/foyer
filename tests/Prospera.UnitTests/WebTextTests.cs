using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class WebTextTests
{
    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(5, "$0.05")]
    [InlineData(123450, "$1,234.50")]
    [InlineData(-4500, "\u2212$45.00")]
    [InlineData(long.MinValue, "\u2212$92,233,720,368,547,758.08")]
    public void Money_is_shown_to_the_cent(long cents, string text) => Assert.Equal(text, MoneyText.Format(cents));

    [Fact]
    public void Money_in_can_have_a_plus() => Assert.Equal("+$120.00", MoneyText.Format(12000, plus: true));

    [Theory]
    [InlineData("1,500.00", 150000)]
    [InlineData(" $1234.5 ", 123450)]
    [InlineData("-45", -4500)]
    [InlineData("\u2212$45.00", -4500)]
    [InlineData("+3", 300)]
    public void Typed_money_is_read(string text, long cents)
    {
        Assert.True(MoneyText.TryParse(text, out var read));
        Assert.Equal(cents, read);
        Assert.True(MoneyText.TryParse(MoneyText.ForInput(cents), out var again));
        Assert.Equal(cents, again);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.005")]
    [InlineData("1,50")]
    [InlineData("12 dollars")]
    [InlineData("99999999999999999999")]
    public void Anything_else_is_not_money(string? text) => Assert.False(MoneyText.TryParse(text, out _));

    [Theory]
    [InlineData("/prospera/people?a=1#b", "/prospera/people?a=1#b")]
    [InlineData("/", "/")]
    [InlineData(null, "/prospera/overview")]
    [InlineData("people", "/prospera/overview")]
    [InlineData("//evil.example", "/prospera/overview")]
    [InlineData("/\\evil.example", "/prospera/overview")]
    [InlineData("/\n/evil.example", "/prospera/overview")]
    [InlineData("https://evil.example", "/prospera/overview")]
    public void Only_a_path_on_this_site_is_gone_back_to(string? url, string safe) => Assert.Equal(safe, LocalUrl.Safe(url));
}
