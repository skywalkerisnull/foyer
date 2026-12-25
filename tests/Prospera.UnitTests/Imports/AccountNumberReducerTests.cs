using Prospera.Server.Imports;

namespace Prospera.UnitTests.Imports;

public class AccountNumberReducerTests
{
    [Theory]
    [InlineData("Transfer 062-000 12345678", "Transfer 5678")]
    [InlineData("Transfer 062-000-12345678 rent", "Transfer 5678 rent")]
    [InlineData("Transfer to 062-000", "Transfer to")]
    [InlineData("From 062-000 savings", "From savings")]
    [InlineData("1234 5678 9012 3456", "3456")]
    [InlineData("Card 1234-5678-9012-3456 used", "Card 3456 used")]
    [InlineData("xx123456", "xx3456")]
    [InlineData("062-000", "")]
    public void Account_numbers_keep_their_last_four_digits_and_BSBs_go(string text, string expected) =>
        Assert.Equal(expected, AccountNumberReducer.Reduce(text));

    [Theory]
    [InlineData("Paid 25/12/2026")]
    [InlineData("2026-12-25")]
    [InlineData("Paid 25-12-2026")]
    [InlineData("Paid 25/12/2026 14:30")]
    [InlineData("SYDNEY 2000 25/12/2026")]
    [InlineData("Order 12345")]
    [InlineData("25 Dec 2026 14 items")]
    [InlineData("")]
    public void Dates_and_short_numbers_are_left_alone(string text) => Assert.Equal(text, AccountNumberReducer.Reduce(text));

    [Theory]
    [InlineData("2026-12-25 12345678", "2026-12-25 5678")]
    [InlineData("25/12 123456789", "25/12 6789")]
    [InlineData("25 Dec 12345678", "25 Dec 5678")]
    [InlineData("12-34-5678", "5678")] // not a date
    public void A_date_beside_an_account_number_does_not_hide_it(string text, string expected) =>
        Assert.Equal(expected, AccountNumberReducer.Reduce(text));
}
